using System.Runtime.InteropServices;

namespace Paperline;

internal static unsafe class PdfNative
{
    private const string Library = "pdfium";

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Matrix(float A, float B, float C, float D, float E, float F);

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Point(float X, float Y);

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Size(float Width, float Height);

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Rect(float Left, float Top, float Right, float Bottom);

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Quad(Point TopLeft, Point TopRight, Point BottomLeft, Point BottomRight);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileWriter
    {
        internal int Version;
        internal delegate* unmanaged[Cdecl]<FileWriter*, nint, uint, int> WriteBlock;
        internal nint State;
    }

    // The version 1 callback table is used for drawing AcroForm appearances.
    // The non-V8 build never executes document JavaScript.
    [StructLayout(LayoutKind.Sequential)]
    internal struct FormInfo
    {
        internal int Version;
        internal nint Release, Invalidate, OutputSelectedRect, SetCursor, SetTimer, KillTimer, GetLocalTime;
        internal nint OnChange, GetPage, GetCurrentPage, GetRotation, ExecuteNamedAction, SetTextFieldFocus;
        internal nint DoUriAction, DoGoToAction, JavaScriptPlatform;
    }

    [DllImport(Library)] internal static extern void FPDF_InitLibrary();
    [DllImport(Library)] internal static extern nint FPDF_LoadMemDocument64(nint data, nuint length, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Library)] internal static extern uint FPDF_GetLastError();
    [DllImport(Library)] internal static extern nint FPDF_CreateNewDocument();
    [DllImport(Library)] internal static extern void FPDF_CloseDocument(nint document);
    [DllImport(Library)] internal static extern int FPDF_GetPageCount(nint document);
    [DllImport(Library)] internal static extern int FPDF_GetPageSizeByIndexF(nint document, int index, out Size size);
    [DllImport(Library)] internal static extern uint FPDF_GetDocPermissions(nint document);
    [DllImport(Library)] internal static extern int FPDF_GetSecurityHandlerRevision(nint document);
    [DllImport(Library)] internal static extern nint FPDF_LoadPage(nint document, int index);
    [DllImport(Library)] internal static extern void FPDF_ClosePage(nint page);
    [DllImport(Library)] internal static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Library)] internal static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Library)] internal static extern int FPDF_DeviceToPage(nint page, int left, int top, int width, int height, int rotation, int x, int y, out double pageX, out double pageY);
    [DllImport(Library)] internal static extern int FPDF_PageToDevice(nint page, int left, int top, int width, int height, int rotation, double x, double y, out int deviceX, out int deviceY);

    [DllImport(Library)] internal static extern nint FPDFBitmap_CreateEx(int width, int height, int format, nint buffer, int stride);
    [DllImport(Library)] internal static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport(Library)] internal static extern void FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Library)] internal static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int left, int top, int width, int height, int rotation, int flags);
    [DllImport(Library)] internal static extern int FPDF_RenderPage(nint device, nint page, int left, int top, int width, int height, int rotation, int flags);
    [DllImport(Library)] internal static extern int FPDF_GetFormType(nint document);
    [DllImport(Library)] internal static extern nint FPDFDOC_InitFormFillEnvironment(nint document, FormInfo* callbacks);
    [DllImport(Library)] internal static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
    [DllImport(Library)] internal static extern void FORM_OnAfterLoadPage(nint page, nint form);
    [DllImport(Library)] internal static extern void FORM_OnBeforeClosePage(nint page, nint form);
    [DllImport(Library)] internal static extern void FPDF_FFLDraw(nint form, nint bitmap, nint page, int left, int top, int width, int height, int rotation, int flags);

    [DllImport(Library)] internal static extern nint FPDFText_LoadPage(nint page);
    [DllImport(Library)] internal static extern void FPDFText_ClosePage(nint textPage);
    [DllImport(Library)] internal static extern int FPDFText_CountChars(nint textPage);
    [DllImport(Library)] internal static extern int FPDFText_GetText(nint textPage, int start, int count, char* buffer);
    [DllImport(Library)] internal static extern int FPDFText_GetCharIndexAtPos(nint textPage, double x, double y, double xTolerance, double yTolerance);
    [DllImport(Library)] internal static extern nint FPDFText_GetTextObject(nint textPage, int index);
    [DllImport(Library)] internal static extern int FPDFText_GetCharOrigin(nint textPage, int index, out double x, out double y);
    [DllImport(Library)] internal static extern int FPDFText_GetMatrix(nint textPage, int index, out Matrix matrix);
    [DllImport(Library)] internal static extern int FPDFText_CountRects(nint textPage, int start, int count);
    [DllImport(Library)] internal static extern int FPDFText_GetRect(nint textPage, int index, out double left, out double top, out double right, out double bottom);
    [DllImport(Library)] internal static extern nint FPDFText_FindStart(nint textPage, char* query, uint flags, int start);
    [DllImport(Library)] internal static extern int FPDFText_FindNext(nint search);
    [DllImport(Library)] internal static extern int FPDFText_GetSchResultIndex(nint search);
    [DllImport(Library)] internal static extern int FPDFText_GetSchCount(nint search);
    [DllImport(Library)] internal static extern void FPDFText_FindClose(nint search);

    [DllImport(Library)] internal static extern int FPDFPage_CountObjects(nint page);
    [DllImport(Library)] internal static extern nint FPDFPage_GetObject(nint page, int index);
    [DllImport(Library)] internal static extern int FPDFPageObj_GetType(nint obj);
    [DllImport(Library)] internal static extern int FPDFPage_RemoveObject(nint page, nint obj);
    [DllImport(Library)] internal static extern int FPDFPage_InsertObject(nint page, nint obj);
    [DllImport(Library)] internal static extern int FPDFPage_InsertObjectAtIndex(nint page, nint obj, nuint index);
    [DllImport(Library)] internal static extern void FPDFPageObj_Destroy(nint obj);
    [DllImport(Library)] internal static extern int FPDFPage_GenerateContent(nint page);
    [DllImport(Library)] internal static extern int FPDFPageObj_GetMatrix(nint obj, out Matrix matrix);
    [DllImport(Library)] internal static extern int FPDFPageObj_GetBounds(nint obj, out float left, out float bottom, out float right, out float top);
    [DllImport(Library)] internal static extern int FPDFPageObj_SetMatrix(nint obj, in Matrix matrix);
    [DllImport(Library)] internal static extern int FPDFPageObj_GetFillColor(nint obj, out uint red, out uint green, out uint blue, out uint alpha);
    [DllImport(Library)] internal static extern int FPDFPageObj_SetFillColor(nint obj, uint red, uint green, uint blue, uint alpha);
    [DllImport(Library)] internal static extern nint FPDFText_LoadFont(nint document, byte* data, uint length, int fontType, int cid);
    [DllImport(Library)] internal static extern nint FPDFText_LoadStandardFont(nint document, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library)] internal static extern void FPDFFont_Close(nint font);
    [DllImport(Library)] internal static extern nuint FPDFFont_GetBaseFontName(nint font, byte* buffer, nuint length);
    [DllImport(Library)] internal static extern int FPDFFont_GetFlags(nint font);
    [DllImport(Library)] internal static extern int FPDFFont_GetWeight(nint font);
    [DllImport(Library)] internal static extern nint FPDFPageObj_CreateTextObj(nint document, nint font, float size);
    [DllImport(Library)] internal static extern int FPDFText_SetText(nint obj, char* text);
    [DllImport(Library)] internal static extern int FPDFTextObj_GetFontSize(nint obj, out float size);
    [DllImport(Library)] internal static extern int FPDFTextObj_SetFontSize(nint obj, float size);
    [DllImport(Library)] internal static extern nint FPDFTextObj_GetFont(nint obj);
    [DllImport(Library)] internal static extern uint FPDFTextObj_GetText(nint obj, nint textPage, char* buffer, uint length);
    [DllImport(Library)] internal static extern int FPDFTextObj_GetTextRenderMode(nint obj);
    [DllImport(Library)] internal static extern int FPDFTextObj_SetTextRenderMode(nint obj, int mode);
    [DllImport(Library)] internal static extern nint FPDFPageObj_NewImageObj(nint document);
    [DllImport(Library)] internal static extern int FPDFImageObj_SetBitmap(nint pages, int pageCount, nint obj, nint bitmap);

    [DllImport(Library)] internal static extern nint FPDFPage_CreateAnnot(nint page, int type);
    [DllImport(Library)] internal static extern void FPDFPage_CloseAnnot(nint annot);
    [DllImport(Library)] internal static extern int FPDFPage_GetAnnotCount(nint page);
    [DllImport(Library)] internal static extern nint FPDFPage_GetAnnot(nint page, int index);
    [DllImport(Library)] internal static extern int FPDFPage_RemoveAnnot(nint page, int index);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetSubtype(nint annot);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetRect(nint annot, out Rect rect);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetRect(nint annot, in Rect rect);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetFlags(nint annot, int flags);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetBorder(nint annot, float horizontalRadius, float verticalRadius, float width);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetColor(nint annot, int colorType, uint red, uint green, uint blue, uint alpha);
    [DllImport(Library)] internal static extern int FPDFAnnot_AppendAttachmentPoints(nint annot, in Quad quad);
    [DllImport(Library)] internal static extern int FPDFAnnot_AddInkStroke(nint annot, Point* points, nuint count);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetStringValue(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key, char* value);
    [DllImport(Library)] internal static extern uint FPDFAnnot_GetStringValue(nint annot, [MarshalAs(UnmanagedType.LPStr)] string key, char* buffer, uint length);

    [DllImport(Library)] internal static extern nint FPDFPage_New(nint document, int index, double width, double height);
    [DllImport(Library)] internal static extern int FPDFPage_GetRotation(nint page);
    [DllImport(Library)] internal static extern void FPDFPage_SetRotation(nint page, int quarterTurns);
    [DllImport(Library)] internal static extern void FPDFPage_Delete(nint document, int index);
    [DllImport(Library)] internal static extern int FPDF_MovePages(nint document, int* indices, uint count, int destinationIndex);
    [DllImport(Library)] internal static extern int FPDF_ImportPagesByIndex(nint destination, nint source, int* indices, uint count, int destinationIndex);
    [DllImport(Library)] internal static extern int FPDF_SaveAsCopy(nint document, FileWriter* writer, uint flags);

    [DllImport(Library)] internal static extern nint FPDFBookmark_GetFirstChild(nint document, nint parent);
    [DllImport(Library)] internal static extern nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);
    [DllImport(Library)] internal static extern uint FPDFBookmark_GetTitle(nint bookmark, char* buffer, uint length);
    [DllImport(Library)] internal static extern nint FPDFBookmark_GetDest(nint document, nint bookmark);
    [DllImport(Library)] internal static extern int FPDFDest_GetDestPageIndex(nint document, nint destination);
    [DllImport(Library)] internal static extern nint FPDFLink_GetLinkAtPoint(nint page, double x, double y);
    [DllImport(Library)] internal static extern nint FPDFLink_GetDest(nint document, nint link);
    [DllImport(Library)] internal static extern nint FPDFLink_GetAction(nint link);
    [DllImport(Library)] internal static extern uint FPDFAction_GetType(nint action);
    [DllImport(Library)] internal static extern uint FPDFAction_GetURIPath(nint document, nint action, byte* buffer, uint length);
}
