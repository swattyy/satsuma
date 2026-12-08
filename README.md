# Satsuma

Convert files while you're dragging them. Start dragging a file, tap Shift, and drop it on the format you want. The converted copy shows up next to the original.

Windows 10 and 11, and macOS 13 or later ([macOS notes](#macos)). Everything runs locally, nothing is uploaded.

<p align="center">
  <img src="docs/wheel-convert.png" width="380" alt="Convert wheel for a JPG with WEBP highlighted">
  <img src="docs/wheel-tools-dark.png" width="380" alt="Tools wheel in dark mode">
</p>

## Download

Grab the latest `Satsuma-Setup` .exe from the [releases page](https://github.com/swattyy/satsuma/releases/latest) and run it. It installs for your account (no admin needed), adds Satsuma to the Start menu and opens it. Uninstall it from Settings > Apps like any other app.

Windows will probably warn you the first time because the installer isn't signed. Click "More info" and then "Run anyway".

There's also a zip on the same page if you'd rather not install anything: unzip it and run `Satsuma.exe`.

Audio and video conversion also needs FFmpeg. There's an install button under Settings > Engines (it runs `winget install Gyan.FFmpeg.Essentials`).

## Using it

While you're dragging a file (from Explorer, the desktop, a browser, wherever), tap one of these:

| Key | Wheel | What's on it |
|---|---|---|
| Shift | Convert | Other formats for that file |
| Ctrl | Tools | Compress, resize, crop, trim, merge, OCR, redact, ... |
| Alt | Actions | Share, shelf, copy, move, copy path, terminal, open with |

Drop on a segment to run it. Dropping in the middle or outside the wheel cancels. Tapping another key switches wheels, and tapping the same key again closes the wheel. You can change the keys in Settings (right-click the tray icon).

When a conversion finishes, a small bubble shows the new file name. Click it to open the folder.

## Shelf, snips and notes (Windows)

The shelf is a small always-on-top panel for files you're about to use somewhere else. It's organized by project, and every project has three tabs:

- **Files**: drop files on it (or use Float on the Actions wheel), then drag them out into any app. Right-click a file to copy it, copy it as a picture, copy its path, keep a copy in the project folder, or move it to another project. Removing a file from the shelf never deletes it.
- **Notes**: separate notes, each with its own title. Paste a link or type a title in the box at the top and press Enter, or drop a link or some text onto the shelf. A note with a link gets an open button (a Google Sheet link shows up as "Google Sheet" until you name it), and you can drag a note out into a chat or browser. Right-click a note to copy it, move it to another project or delete it.
- **To-do**: a checklist. Press Enter to add, tick to finish, "Clear done" to tidy up.

Each project is also a real folder under `Documents\Satsuma Shelf\<project>`. Anything saved into that folder, by you, a script or an AI assistant, shows up on the shelf by itself, and a folder you make there becomes a project.

| Shortcut | What it does |
|---|---|
| Ctrl+Alt+S | Snip: drag a box on the screen. The picture is saved to the current project and copied, so you can paste it straight into a chat. |
| Ctrl+Alt+T | Copy text from the screen: drag a box around some text and it's read and copied. |
| Ctrl+Alt+Space | Show or hide the shelf. |

You can change or turn off the shortcuts in Settings.

Copying text from an image file works the same way: drag the image, tap Ctrl and drop it on **Text**. A window shows every word it found. Drag a box over just the part you want, or click words. Things like MAC addresses, IP addresses, emails and links get their own copy buttons; a MAC printed as `64167FCAA966` is offered as `64:16:7F:CA:A9:66`.

### From the command line, or from Claude Code

Other programs can put things on the shelf. This works whether Satsuma is running or not:

```
Satsuma.exe --shelf <files...> [--project <name>] [--copy]
Satsuma.exe --todo "Call the ISP" [--project <name>]
Satsuma.exe --note "https://docs.google.com/..." [--title "Budget tracker"] [--project <name>]
```

`--copy` copies the files into the project folder instead of linking to where they are. Each `--note` makes a new note; `--title` names it. The installer puts Satsuma at `%LOCALAPPDATA%\Programs\Satsuma\Satsuma.exe`.

To have Claude Code hand you the files it makes, add something like this to your `CLAUDE.md`:

```
When you create a file I'm meant to use or share (an image, a document, an export), put it on my
Satsuma shelf so I can drag it where it needs to go:
& "$env:LOCALAPPDATA\Programs\Satsuma\Satsuma.exe" --shelf "<full path>" --project "<project name>"
When you give me a link I will want to keep (a sheet, a doc, a dashboard), save it as a note:
& "$env:LOCALAPPDATA\Programs\Satsuma\Satsuma.exe" --note "<url>" --title "<what it is>" --project "<project name>"
```

Or tell it to save those files straight into `Documents\Satsuma Shelf\<project>`.

## Formats

| From | To |
|---|---|
| JPG, PNG, WebP, HEIC, AVIF, TIFF, BMP, ICO, camera RAW, SVG | JPG, PNG, WEBP, HEIC, AVIF, PDF, TIFF, BMP, ICO |
| GIF | MP4, WEBM, animated WEBP, PNG, JPG, PDF |
| MP4, MOV, MKV, WebM, AVI, WMV and other video | MP4, MOV, MKV, WEBM, AVI, WMV, GIF, MP3 |
| MP3, M4A, WAV, FLAC, OGG, Opus, AIFF, WMA and other audio | MP3, M4A, WAV, FLAC, OGG, OPUS, AIFF, WMA |
| PDF | DOCX, PNG, JPG, TXT, Markdown, HTML, EPUB, PPTX |
| DOCX, DOC, ODT, RTF | PDF, DOCX, TXT, Markdown, HTML, RTF, ODT, EPUB |
| Markdown, TXT, HTML, EPUB | HTML, DOCX, PDF, TXT, Markdown, EPUB, RTF |
| PPTX, PPT, ODP | PDF, PNG or JPG per slide, PPTX |
| XLSX, XLS, ODS, CSV, TSV | XLSX, CSV, TSV, ODS, JSON, PDF, HTML |
| SRT, VTT | SRT, VTT, TXT |
| ZIP, TAR, TAR.GZ, 7Z, RAR, XZ, ISO, ... | extract, ZIP, TAR, TAR.GZ, 7Z |
| Folders and mixed selections | ZIP, TAR, TAR.GZ, 7Z |

A few details:

- Video gets remuxed when the codecs already fit the new container, so MOV to MP4 is usually instant. Otherwise it's re-encoded, on an NVIDIA GPU if there is one.
- Word, Excel and PowerPoint files go through Office when it's installed. Without Office, DOCX, Markdown, HTML, EPUB, CSV, XLSX and ODS still work. Slides need PowerPoint.
- HEIC, AVIF and RAW decoding uses the Windows codecs from the Microsoft Store (HEIF, AV1 and Raw Image extensions).
- Text documents are printed to PDF with Edge running headless.
- Photo metadata (date, camera, location) is kept when converting. You can turn that off in Settings.

## Tools

- Images: compress (quality, target file size or max dimensions, with a size estimate), resize, crop, rotate, remove metadata, copy text (OCR), blur faces or text, put on a background, make a PDF, collage
- Video and audio: compress (presets or a target size like 25 MB), trim, mute, scale to 720p, rotate, save a frame, even out loudness, mono, fade, merge
- PDF: split, keep selected pages, save embedded images, compress, merge, copy text, word count

## Building

You need the .NET 10 SDK.

```
dotnet publish src/Satsuma -c Release -r win-x64 --self-contained true -o dist/Satsuma
```

To build the installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php) and compile `installer/Satsuma.iss` after publishing. It writes `Satsuma-Setup-<version>.exe` to `dist/release`. The wizard images in `installer/art` come from `Satsuma.exe --make-installer-art installer/art`.

For a quick local install without the installer, `Install.ps1` copies a build to `%LOCALAPPDATA%\Programs\Satsuma` and adds a Start menu shortcut. `Install.ps1 -Uninstall` removes it.

## How it works

Quick tour of the code:

- `Native/InputMonitor.cs`: low-level keyboard and mouse hooks. A key only opens the wheel if a mouse button is held, the pointer has moved past the drag threshold, and a real OLE drag is in progress (the shell's drag image window, or OLE's capture window). Full-screen apps are skipped so games aren't affected.
- `Wheel/`: the wheel is a layered window drawn with SkiaSharp. It's also a normal OLE drop target, so Windows hands it the dragged files. It always answers "copy", so the app you dragged from never deletes the original.
- `Overlay/OverlayThread.cs`: the render loop. It animates at the monitor's refresh rate (paced with DwmFlush) and goes idle when nothing is moving. All the motion is spring-based.
- `Ops/`: what each wheel offers for a given set of files (`Catalog*.cs`), plus the converters and tools.
- `UI/`: tray icon, settings, welcome window, the floating shelf and the tool dialogs (WPF).

There are some command line switches for testing without touching the mouse:

| Switch | What it does |
|---|---|
| `--convert <target> <files>` | run a conversion, e.g. `--convert webp photo.jpg` |
| `--tool <id> <files>` | run a tool with default options, e.g. `--tool rotate photo.jpg` |
| `--list <files>` | print what each wheel would show |
| `--selftest <files>` | check the drop handling and segment hit-testing |
| `--render-test <dir>` | render the wheel and progress bubbles to PNGs |
| `--render-ui <dir> <image> <video> <audio> <pdf>` | render every window and dialog to PNGs |
| `--demo-wheel [convert/tools/actions]` | show the wheel at the pointer without dragging |

Add `--result out.json` to any of them to get the result as JSON. `--render-shelf <dir> <image>` renders the shelf tabs, the text picker and Settings to PNGs, OCRs the image, and checks that result bubbles close on their own.

## macOS

The Mac version (in [`mac/`](mac)) works the same way, with Shift for Convert, Command for Tools and Option for Actions (you can change them in Settings). It needs macOS 13 or later and runs natively on Apple silicon and Intel Macs. The project shelf, notes, to-dos, snipping and the text picker are Windows-only for now.

### Installing on a Mac

1. Download `Satsuma-<version>-mac.dmg` from the [releases page](https://github.com/swattyy/satsuma/releases/latest), open it and drag Satsuma into Applications.
2. Open Satsuma. The app isn't signed with an Apple Developer ID, so macOS blocks it the first time:
   - macOS 15 and later: open System Settings > Privacy & Security, scroll down to the message about Satsuma and click "Open Anyway", then confirm.
   - macOS 13 and 14: right-click Satsuma in Applications, choose Open, then click Open again.
3. Turn on Satsuma in System Settings > Privacy & Security > Accessibility when the welcome window asks. Satsuma only uses it to notice the key you tap while you're dragging. Because the app isn't signed, macOS may ask for this again after you install an update.

Satsuma sits in the menu bar and has no Dock icon. Its menu has Pause, Open Shelf, How It Works, Settings and Quit.

What the Mac version uses:

- Images go through ImageIO, which reads HEIC, AVIF, WebP and camera RAW without any extras. WebP output, including animated WebP from a GIF, uses a bundled copy of libwebp. AVIF output needs FFmpeg.
- MP4, MOV, M4A, WAV, AIFF and FLAC are handled by AVFoundation and Core Audio, with hardware video encoding. MP3, OGG, OPUS and WMA output, MKV, WEBM, AVI and WMV, and the loudness tool need FFmpeg. Settings > Engines runs `brew install ffmpeg` if you have [Homebrew](https://brew.sh).
- Documents use the same engine as TextEdit, so DOCX, DOC, RTF and ODT work both ways without Word. PDFs are printed with WebKit.
- Slides, XLS/XLSB, WordPerfect and PDF to PPTX need [LibreOffice](https://www.libreoffice.org); without it those segments stay hidden.
- OCR and face detection use Vision.

### Building the Mac version

You need Xcode 15 or later.

```
cd mac
swift build
swift test
scripts/build-app.sh
```

`build-app.sh` writes `build/Satsuma.app` and `build/Satsuma-<version>-mac.dmg` (the version is in `mac/VERSION`). It signs ad hoc by default. With a Developer ID, set `SIGN_ID="Developer ID Application: Your Name (TEAMID)"`, and to notarize, also set `NOTARY_PROFILE` to a profile saved with `xcrun notarytool store-credentials`.

The command line switches above work on the Mac too (`Satsuma.app/Contents/MacOS/Satsuma --convert webp photo.jpg`), plus `--make-samples <dir>` to write test files and `--engines all|none` to make `--list` pretend LibreOffice is or isn't there. `swift test` checks that every wheel matches the Windows app, using lists recorded from `Satsuma.exe --list` in `mac/Tests/Fixtures`. The `mac` GitHub Actions workflow builds the app, runs the conversions on sample files, renders the wheel, bubble and dialogs to PNGs and uploads the disk image.

## Privacy

Satsuma doesn't make network requests. The only download is FFmpeg, and only if you click its install button. On Windows the log is at `%LOCALAPPDATA%\Satsuma\satsuma.log` and settings are in `%APPDATA%\Satsuma\settings.json` (the shelf is saved next to it in `shelf.json`). On a Mac they're at `~/Library/Logs/Satsuma/satsuma.log` and `~/Library/Application Support/Satsuma/settings.json`.

## Known issues

- No support for Pages or Keynote files, and no PDF to XLSX.
- ODT output needs Word, and slide conversions need PowerPoint.
- Windows doesn't let apps running as admin drag into normal apps, so drags from an elevated window won't reach the wheel unless Satsuma also runs as admin.
- Builds aren't code-signed, so SmartScreen warns about them, and Smart App Control may block them on some PCs.
- On a Mac, Windows' "Convert to PNG" text under the dragged icon has no equivalent; the center of the wheel shows the same thing.

## License

MIT, see [LICENSE](LICENSE). The Windows app uses [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT), [PdfPig](https://github.com/UglyToad/PdfPig) (Apache 2.0) and [Markdig](https://github.com/xoofx/markdig) (BSD 2-Clause). The Mac app uses Apple's frameworks and [libwebp](https://chromium.googlesource.com/webm/libwebp) (BSD 3-Clause), included as source in [`mac/Sources/CWebP`](mac/Sources/CWebP). FFmpeg isn't bundled. Full notices are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
