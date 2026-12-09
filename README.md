# Paperline PDF

Paperline is an offline desktop PDF reader and editor. It opens maximized with the Pages and Tools panels closed, including when you launch it with a PDF.

## Run

Download a published executable from [GitHub Releases](https://github.com/puturcz/Paperline/releases) or build the current source with the commands below.

- **Windows x64** — double-click `Paperline-windows-x64.exe`.
- **Linux x86_64** — run the commands below from this folder. Use a glibc-based Linux desktop with X11 or XWayland and the usual system libraries for .NET and Avalonia. The executable bundles the .NET runtime and the PDF engine. [Avalonia platform requirements](https://v11.docs.avaloniaui.net/docs/overview/supported-platforms/) · [.NET Linux dependencies](https://learn.microsoft.com/en-us/dotnet/core/install/linux)

```sh
chmod +x Paperline-linux-x64
./Paperline-linux-x64
```

Drag PDFs into the window, select them with Ctrl+O, or pass their paths as arguments when launching either executable. PDFs open in tabs. Use Ctrl+Tab and Ctrl+Shift+Tab to switch tabs or Ctrl+W to close the current one. Each tab keeps its own reading position, zoom, and change history.

## Work with a PDF

- **Read.** PDFs open at **Fit width**. Use **Two pages** in the footer to pair pages side by side in continuous rows. Short wheel or touchpad gestures move precisely, and sustained gestures speed up. Hold Ctrl and scroll to zoom around the pointer up to **1000%**. Hold Space and drag to pan. Search across pages, select and copy text, and follow links. Open **Pages** on the right for thumbnails and bookmarks.
- **Zoom into drawings.** Paperline draws supported PDF linework and text as vectors. PDFium renders form fields, layered PDFs, and other pages that need its renderer in detailed viewport regions. Scanned pages retain the detail of their source images.
- **Edit.** Open **Tools** on the left to replace an editable text run or place new text and images. Choose a font family, size, color, bold, and italic in the text editor. Use **Copy text format** to sample existing text before adding more. Added text snaps to nearby baselines by default. Hold Shift to place it freely. Replacement keeps the run’s position and works best when the new text fits the original space.
- **Recognize text.** Use **Recognize text (OCR)** in **Tools** for the current page or the entire PDF. OCR runs locally and adds a searchable, selectable text layer while preserving the original scan. The bundled model reads printed Latin-script text, including English and Czech. Existing searchable pages are skipped. Save the PDF to keep the recognized text, or undo OCR through **Change history**.
- **Mark up.** Highlight text or an area, draw with the pen, and add or remove notes and markup.
- **Organize.** Create blank PDFs, insert or delete pages, rotate and reorder pages, and append or extract selected pages. Use **Combine PDFs** in the top-right menu to merge files into a new document.
- **Export and save.** Export the current page as PNG or the document’s selectable text as TXT. **Save** (Ctrl+S) writes to the current file, and **Save as** (Ctrl+Shift+S) lets you choose a new location. Saving a new PDF asks for a filename.
- **Print.** Select the printer icon or press Ctrl+P to preview the current PDF, including unsaved edits. Set page ranges, copies, paper size, orientation, sidedness, scaling, and color beside the live preview, then select **Print**. Paperline loads the selected printer's defaults and available choices. Open **Printer properties…** for the Windows driver's options or **More printer settings** for options reported by CUPS on Linux. Linux printing uses the system CUPS tools `lp`, `lpstat`, and `lpoptions`.
- **Restore changes.** Open **Change history** (Ctrl+H), select an earlier action, and choose **Restore version**. Undo and Redo move between retained versions. Redo remains available after restoring a version until you make a new edit.

Paperline follows the system theme at startup and updates when it changes. The top-right menu offers **System**, **Light**, and **Dark** under **Theme**, along with shortcuts and third-party notices.

Under **Language** in the same menu, choose **English** or **Čeština**. **System (default)** uses Czech on Czech systems and English on other systems. Paperline applies language changes immediately and remembers your selection.

## Updates

Open **About Paperline PDF** in the top-right menu to see the running version and update settings. Paperline checks the public release feed at startup and every six hours. The update window shows the check status and download progress. After verifying and installing the executable, Paperline waits for active work to finish, prompts for unsaved changes, and restarts automatically. It reopens saved local PDFs and removes old updater backups when the previous process releases them. [Paperline releases](https://github.com/puturcz/Paperline/releases)

To publish an update, build both executables with a higher **Version** than the last release. Create a full GitHub release with a matching tag such as `v1.4.0` for version `1.4.0`. Attach the built executables as `Paperline-windows-x64.exe` and `Paperline-linux-x64`. Paperline reads the version and the SHA-256 digests from GitHub Releases. [GitHub Releases API](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)

## Build from source

Use the .NET 10 SDK. Each publish command creates a single executable for the named platform.

```sh
dotnet publish src/Paperline.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/windows
dotnet publish src/Paperline.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o publish/linux
```
