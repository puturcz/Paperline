using System.Globalization;
using System.Text;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private sealed record SaveTarget(string Name, string? LocalPath, IStorageFile? File)
    {
        internal SaveTarget(string path) : this(Path.GetFileName(path), path, null) { }
        internal SaveTarget(IStorageFile file) : this(file.Name, file.TryGetLocalPath(), file) { }
    }

    private static FilePickerFileType PdfType => new(Translate("PdfFiles"))
        { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };
    private static FilePickerFileType ImageType => new(Translate("Images"))
        { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"], MimeTypes = ["image/png", "image/jpeg", "image/webp"] };
    private static FilePickerFileType PngType => new(Translate("PngImage"))
        { Patterns = ["*.png"], MimeTypes = ["image/png"] };
    private static FilePickerFileType TextType => new(Translate("TextFile"))
        { Patterns = ["*.txt"], MimeTypes = ["text/plain"] };

    private async Task OpenPdfAsync()
    {
        var files = await PickFilesAsync(Translate("OpenAPdf"), PdfType, multiple: true);
        await OpenTabsAsync(files.Select(file => new SaveTarget(file)));
    }

    private Task OpenPathsAsync(IEnumerable<string> paths) =>
        OpenTabsAsync(paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => new SaveTarget(path)));

    private async Task OpenTabsAsync(IEnumerable<SaveTarget> targets)
    {
        foreach (var candidate in targets)
        {
            try
            {
                var target = candidate.LocalPath is { } path ? candidate with { LocalPath = Path.GetFullPath(path) } : candidate;
                if (FindOpenTab(target) is { } existing)
                {
                    SelectTab(existing);
                    continue;
                }
                await using var stream = target.File is { } source
                    ? await source.OpenReadAsync() : File.OpenRead(target.LocalPath!);
                var file = await OpenStreamAsync(stream, target.Name);
                if (file is not null) AddTab(file, target.Name, target);
            }
            catch (Exception exception)
            {
                await MessageAsync(Translate("OpenAPdf"), $"{candidate.Name}\n\n{exception.Message}");
            }
        }
    }

    private DocumentTab? FindOpenTab(SaveTarget target, DocumentTab? except = null) =>
        _tabs.FirstOrDefault(tab => !ReferenceEquals(tab, except) && tab.Target is { } open && SameFile(open, target));

    private static bool SameFile(SaveTarget first, SaveTarget second) =>
        first.LocalPath is { } a && second.LocalPath is { } b
            ? string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            : first.File is { } source && second.File is { } destination && source.Path == destination.Path;

    private async Task<PdfFile?> ReadPdfAsync(IStorageFile source)
    {
        await using var stream = await source.OpenReadAsync();
        return await OpenStreamAsync(stream, source.Name);
    }

    private async Task<PdfFile?> OpenStreamAsync(Stream stream, string name)
    {
        var bytes = await ReadBytesAsync(stream, 384, "PdfTooLarge");
        string? password = null;
        while (true)
        {
            try { return await Task.Run(() => PdfDocument.Open(bytes, password)); }
            catch (PdfPasswordException)
            {
                var response = await PromptAsync(Translate("PasswordRequired"), Translate("EnterPassword", name),
                    hint: password is null ? null : Translate("WrongPassword"), password: true, submit: Translate("OpenPdf"));
                if (response is null) return null;
                password = response.Text;
            }
        }
    }

    private async Task NewPdfAsync()
    {
        var file = await Task.Run(() => PdfDocument.Create(document => document.InsertBlank(0)));
        AddTab(file, Translate("UntitledFilename"));
    }

    private Task<bool> SavePdfAsync(bool chooseLocation = false) =>
        _activeTab is { } tab ? SaveTabAsync(tab, chooseLocation) : Task.FromResult(false);

    private async Task<bool> SaveTabAsync(DocumentTab tab, bool chooseLocation = false)
    {
        var current = tab.File;
        var target = tab.Target;
        if (chooseLocation || target is null)
        {
            var file = await PickSaveAsync(Translate("SavePdfAs"), Path.GetFileNameWithoutExtension(tab.Name), "pdf", PdfType);
            if (file is null) return false;
            target = new SaveTarget(file);
        }

        if (FindOpenTab(target, tab) is not null)
            throw new PdfException(Translate("FileOpenInAnotherTab", target.Name));
        await WriteFileAsync(target, current.Bytes);
        tab.MarkSaved(target, current);
        if (ReferenceEquals(tab, _activeTab)) _status = Translate("SavedFile", tab.Name);
        UpdateCommands();
        return true;
    }

    private async Task<List<PdfFile>?> ReadManyAsync(IReadOnlyList<IStorageFile> files)
    {
        var sources = new List<PdfFile>(files.Count);
        foreach (var source in files)
        {
            var file = await ReadPdfAsync(source);
            if (file is null) return null;
            if (!file.Info.CanCopy) throw new PdfException(Translate("CannotCopyPages", source.Name));
            sources.Add(file);
        }
        return sources;
    }

    private async Task CombineAsync()
    {
        var files = await PickFilesAsync(Translate("ChooseCombinePdfs"), PdfType, multiple: true);
        if (files.Count == 0) return;
        if (files.Count < 2)
        {
            await MessageAsync(Translate("CombinePdfs"), Translate("ChooseTwoPdfs"));
            return;
        }
        var sources = await ReadManyAsync(files);
        if (sources is null) return;
        var combined = await Task.Run(() => PdfDocument.Create(destination =>
        {
            foreach (var source in sources) destination.Append(source);
        }));
        var action = new UiMessage("CombinedPdfs", files.Count);
        AddTab(combined, Translate("CombinedFilename"), initialAction: action);
        _status = action.Text;
    }

    private async Task AppendAsync()
    {
        var files = await PickFilesAsync(Translate("ChooseAppendPdfs"), PdfType, multiple: true);
        if (files.Count == 0) return;
        var sources = await ReadManyAsync(files);
        if (sources is null) return;
        await ApplyEditAsync(new("PagesAppended"), (document, _) =>
        {
            var start = document.Append(sources[0]);
            foreach (var source in sources.Skip(1)) document.Append(source);
            return start;
        }, includePageInHistory: false);
    }

    private async Task ExtractAsync()
    {
        if (_file is not { } current) return;
        var input = await PromptAsync(Translate("ExtractPages"), Translate("PagesToCopy"), (_page + 1).ToString(CultureInfo.InvariantCulture),
            hint: Translate("PageRangeHint", current.Info.PageCount), submit: Translate("Continue"));
        if (input is null) return;
        var pages = ParsePages(input.Text, current.Info.PageCount);
        var target = await PickSaveAsync(Translate("SaveExtractedPages"), BaseName + "-pages", "pdf", PdfType);
        if (target is null) return;
        var extracted = await Task.Run(() => PdfDocument.Create(document => document.Append(current, pages)));
        await WriteFileAsync(target, extracted.Bytes);
        _status = Translate("SavedExtractedPages", pages.Length);
    }

    internal static int[] ParsePages(string text, int pageCount)
    {
        var pages = new List<int>();
        var seen = new HashSet<int>();
        foreach (var entry in text.Replace('–', '-').Split(',', StringSplitOptions.TrimEntries))
        {
            var range = entry.Split('-', StringSplitOptions.TrimEntries);
            var last = 0;
            if (range.Length > 2 || !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                || (range.Length == 2 && !int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out last)))
                throw new PdfException(Translate("InvalidPageRanges"));
            if (range.Length == 1) last = first;
            if (first < 1 || last < first || last > pageCount)
                throw new PdfException(Translate("PageRangesOutOfBounds", pageCount));

            for (var index = first - 1; index < last; index++)
                if (seen.Add(index)) pages.Add(index);
        }
        return pages.ToArray();
    }

    private async Task ExportPngAsync()
    {
        if (_file is not { } current) return;
        var page = _page;
        var target = await PickSaveAsync(Translate("ExportPng"), $"{BaseName}-page-{page + 1}", "png", PngType);
        if (target is null) return;
        var raster = await Task.Run(() => PdfDocument.Read(current, document => document.Render(page, 2, 0, 0, 1)));
        using var bitmap = PdfCanvas.ToBitmap(raster);
        using var output = new MemoryStream();
        bitmap.Save(output);
        await WriteFileAsync(target, output.ToArray());
        _status = Translate("ExportedPng", page + 1);
    }

    private async Task ExportTextAsync()
    {
        if (_file is not { } current) return;
        var text = await Task.Run(() => PdfDocument.Read(current, document => document.ExtractText()));
        if (string.IsNullOrWhiteSpace(text.Replace("\f", "")))
        {
            await MessageAsync(Translate("ExportText"), Translate("NoExportableText"));
            return;
        }
        var target = await PickSaveAsync(Translate("ExportDocumentText"), BaseName, "txt", TextType);
        if (target is null) return;
        await WriteFileAsync(target, Encoding.UTF8.GetBytes(text));
        _status = Translate("DocumentTextExported");
    }

    private string BaseName => Path.GetFileNameWithoutExtension(_fileName);

    private Task<IReadOnlyList<IStorageFile>> PickFilesAsync(string title, FilePickerFileType type, bool multiple = false) =>
        StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = multiple, FileTypeFilter = [type, FilePickerFileTypes.All]
        });

    private Task<IStorageFile?> PickSaveAsync(string title, string name, string extension, FilePickerFileType type) =>
        StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = name, DefaultExtension = extension, FileTypeChoices = [type],
            ShowOverwritePrompt = true
        });

    private static async Task<byte[]> ReadBytesAsync(Stream input, int maxMegabytes, string limitMessage)
    {
        var limit = maxMegabytes * 1024L * 1024;
        if (input.CanSeek)
        {
            if (input.Length > limit) throw new PdfException(Translate(limitMessage, maxMegabytes));
            var data = new byte[checked((int)input.Length)];
            await input.ReadExactlyAsync(data);
            return data;
        }

        using var copy = new MemoryStream();
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            if (copy.Length + read > limit) throw new PdfException(Translate(limitMessage, maxMegabytes));
            copy.Write(buffer, 0, read);
        }
        return copy.ToArray();
    }

    private Task WriteFileAsync(IStorageFile file, byte[] bytes)
    {
        var target = new SaveTarget(file);
        if (FindOpenTab(target) is not null)
            throw new PdfException(Translate("FileOpenInTab", target.Name));
        return WriteFileAsync(target, bytes);
    }

    private static async Task WriteFileAsync(SaveTarget target, byte[] bytes)
    {
        var path = target.LocalPath;
        if (path is null)
        {
            await using var destination = await target.File!.OpenWriteAsync();
            if (destination.CanSeek) destination.SetLength(0);
            await destination.WriteAsync(bytes);
            return;
        }

        var directory = Path.GetDirectoryName(path)!;
        var temporary = Path.Combine(directory, $".paperline-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = !_busy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_busy || e.DataTransfer.TryGetFiles() is not { } items) return;
        var files = items.OfType<IStorageFile>().ToArray();
        if (files.Length == 0) return;
        e.Handled = true;
        await CommandAsync(() => OpenTabsAsync(files.Select(file => new SaveTarget(file))));
    }
}
