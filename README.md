# Tullivo

**Find the wildlife in a full memory card.** Tullivo is a free Windows app for reviewing trail camera photos and videos. Browse with the arrow keys, let the detector look for animals and people, then save your favourites in a searchable local library.

**[Download the Windows installer (x64)](https://github.com/asdasd-123/Tullivo/releases/latest/download/Tullivo-Setup-x64.msi)** · [Portable ZIP](https://github.com/asdasd-123/Tullivo/releases/latest/download/Tullivo-Windows-x64.zip) · [Quick guide (PDF)](output/pdf/Tullivo-Quick-Guide.pdf) · [Release notes](https://github.com/asdasd-123/Tullivo/releases/latest)

![Tullivo library with wildlife thumbnails, dates, tags, favourites and a search bar](docs/screenshots/library.png)

Tullivo recognises JPG, JPEG, PNG, WebP and BMP photos, plus MP4, MOV, AVI, MKV, M4V, MTS, M2TS, WMV, MPG and MPEG videos. Playback depends on the codec the camera used.

## Your first import

1. Run the installer. If you chose the ZIP, select **Extract All** and open `Tullivo.exe` inside the extracted folder. Keep the other files alongside it. The video player is included.
2. Open Tullivo and insert the card. If it doesn't appear, use **Import from card → Choose a folder**. You can also try Tullivo on a folder of existing photos and clips.
3. Check **My library folder**. The default is `Pictures\Tullivo`. Add a place like *Garden* if you want to tag all new files. Tullivo can remember the card and its tags for next time.
4. Choose how to review the card.

| Option | What gets copied |
| --- | --- |
| **Manually choose first** | Browse with **←** and **→**, press **S** to choose or **D** to skip. Select **Done**, then import your choices. |
| **Choose automatically** | Scan for wildlife, people or both. On a mixed card, videos are selected first. Tick photos to include them. Review the matches and confirm the selection. |
| **Import everything** | Copy all listed files, including any you skipped. Check the size and destination in the confirmation window first. |

![Import screen for a garden camera showing 12 photos, three videos, the three review choices and the library folder](docs/screenshots/import.png)

**Originals stay on the card.** Tullivo checks the copies and skips identical files. On a return visit, use **Find new files** when offered. Wait for the import report and check any problems before ejecting the card in Windows.

To open Tullivo automatically next time, enable **Settings → Open Tullivo when I insert a camera card** and save. To exit completely, right-click the robin near the clock and choose **Quit**.

## Let Tullivo scan while you're away

Select **Choose automatically**, pick the subjects and file types, then start the scan. The first time, Tullivo asks before downloading the detector. You can minimise the window and let the screen turn off. Leave the card plugged in and the laptop lid open. The app can keep the PC awake while it works.

- **Likely matches** and **Possible matches** are both included by default. Open either group to review it. **Skip** removes a file from the selection.
- Check **No match** for anything the detector missed. Choose a file there to add it to this import. For a video with a later detection, open **Tags** and use **Show match at** to jump near it.
- Unreadable and unfinished files are listed separately. Check them before reusing the card. The detector can mistake leaves for animals or miss short, distant or obscured visits.
- You can stop and resume. Tullivo checks the file contents and reuses completed results for the same scan settings. **Scanning alone copies nothing into your library.**

### Detector settings

| Choice | First download | How it works |
| --- | ---: | --- |
| **Thorough** (default) | Up to 586 MB | MegaDetector Extra checks the full picture. If unsure, Tullivo uses a second model and inspects the centre and four overlapping close-ups. |
| **RT-DETR Extra** | 278 MB | Uses the larger wildlife detector on the whole picture once per sample. |
| **RT-DETR Compact** | 74 MB | Uses less memory. A good starting point on an older PC, with a greater risk of missing small subjects. |

Video sampling starts at **2 frames per second**. A ten-second clip can take about 21 checks, including a sample near the end. A strong match finishes the file early. Increase sampling to 4 or 8 for very brief visits, or reduce it to 1 for a quicker pass. A large card can take hours, especially with Thorough on a CPU. The percentage is an estimate.

**Automatic** processing tries the GPU through DirectML and falls back to the CPU. Select **CPU only** in Settings if you encounter graphics driver problems. If the detector cannot start on Windows, check the [Microsoft Visual C++ x64 runtime](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist).

<details>
<summary>Models, downloads and local storage</summary>

The built-in scan runs on this PC. Tullivo downloads the selected model files from Zenodo and, for Thorough, Hugging Face. It verifies their SHA-256 hashes and can use them offline. Tullivo does not upload your footage for analysis.

- [Microsoft AI for Good MegaDetector RT-DETR](https://github.com/microsoft/MegaDetector/blob/main/docs/model_zoo.md) · [SPARROW model files](https://zenodo.org/records/22711452)
- [Peking University RT-DETRv2 R101](https://huggingface.co/PekingU/rtdetr_v2_r101vd) · [ONNX Community export](https://huggingface.co/onnx-community/rtdetr_v2_r101vd-ONNX)

These detector variants carry Apache 2.0 licences. See the [model definitions and pinned hashes](src/Tullivo.Prototype/Detection/DetectorModels.cs) and [component notices](packaging/Notices/Components.txt). No Python installation, account or subscription is needed for **Choose automatically**.

Settings, cached models, review state and scan results live under `%LOCALAPPDATA%\Tullivo`. Imported photos and videos stay in ordinary date folders in the library you chose. If that folder is synced by another service, its sync settings still apply.

</details>

## Find and share a sighting

Tullivo prepares nearby previews in both directions as you browse. Zoom into a photo for detail, or loop a video and scrub through it in two-second steps. On a slower computer, leave **Use less memory** enabled.

![A fox in the viewer with tags for species and place, notes, zoom, favourite and Show in Explorer](docs/screenshots/viewer.png)

Tag a sighting with *Fox* and *Garden*, then search **fox garden** in **My library**. Add your own tags, write notes, or use **Select → Tag selected** to label a group. The detector suggests broad categories like *Animal* or *Person*. You choose the species. Filter by date, media type or favourites to narrow a search.

Use **Show in Explorer** to highlight the original file for an email, or press **Ctrl+C** in the viewer and paste it into another folder.

| Keys | Action |
| --- | --- |
| **←** / **→** | Previous / next file |
| **S** / **D** / **Ctrl+Z** | Choose / skip / undo during card review |
| **Space** | Play or pause |
| **Ctrl+←** / **Ctrl+→** | Jump back or forward two seconds |
| **Ctrl+1** through **Ctrl+8** | Set playback speed from 1× to 8× |
| **Z** / **F** | Zoom a photo / toggle full screen |
| **Esc** | Leave full screen or go back |

**Back up the whole library folder**, including the hidden `.tullivo` folder with the catalogue, tags and notes. Quit the app before copying or moving a library. Choose the new location in Settings afterwards.

**To update**, open **Settings → Check for updates → Download and install**. Tullivo checks the signed update information and installer hash before handing over to Windows. If you started with a ZIP, use the installed shortcut afterwards. You can also download a fresh ZIP from [Releases](https://github.com/asdasd-123/Tullivo/releases).

Windows may show **Unknown publisher** because the installer has no Windows code-signing certificate. The signature checked by the built-in updater is separate. To verify a manual download, compare its SHA-256 hash with the matching `.sha256` file on the release page.

## Contributing

[Report a problem or suggest a feature](https://github.com/asdasd-123/Tullivo/issues). Include the Tullivo and Windows versions, what you did and what you expected. For playback or detection issues, the camera model, file format, clip length and detector settings help. Keep faces, locations, private recordings and personal file paths out of public reports.

To build on Windows x64, install Git, [PowerShell 7](https://github.com/PowerShell/PowerShell/releases) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Run these commands in PowerShell.

```powershell
git clone https://github.com/asdasd-123/Tullivo.git
Set-Location Tullivo
.\publish.ps1
.\artifacts\Tullivo\Tullivo.exe
```

The build restores locked NuGet dependencies and produces a self-contained Windows folder and ZIP. To run the checks, close the app and use a Windows desktop session.

```powershell
.\packaging\Test-Release.ps1 -Check library-check,scan-check,family-check,update-check
```

The checks create isolated libraries and generated media under `artifacts\qa`. The standard scan check runs without downloading models. The interface check opens test windows. Use `.\publish.ps1 -Installer` to build an MSI.

The C# app lives in [src/Tullivo.Prototype](src/Tullivo.Prototype). Start with [Family](src/Tullivo.Prototype/Family) for the Avalonia interface, [Library](src/Tullivo.Prototype/Library) for imports and search, [Detection](src/Tullivo.Prototype/Detection) for model inference and video sampling, or [Checks](src/Tullivo.Prototype/Checks) for tests. For a pull request, explain the user-visible change, how you tested it and any trade-offs. Include a screenshot for interface changes.

## Licence and credits

Tullivo is source-available under the [Tullivo Noncommercial Licence 1.0](LICENSE). You can use, study, modify and share it free of charge for noncommercial purposes. Keep shared changes under the same terms. Selling or monetising Tullivo or a modified version is prohibited. Contributions are offered under the same licence. Third-party components retain their own terms.

<details>
<summary>Example photographs</summary>

The screenshots show an example library with sample names, dates and tags. The wildlife photos are available under CC0 on Wikimedia Commons.

[Fox by 272447](https://commons.wikimedia.org/wiki/File:Red_fox_%282230731%29.jpg) ·
[Roe deer by LubosHouska](https://commons.wikimedia.org/wiki/File:Roe_deer_2615377.jpg) ·
[Robin by Shlumble](https://commons.wikimedia.org/wiki/File:European_robin_%28Erithacus_rubela%29_at_Borthwood_Lynch_%281%29.jpg) ·
[Hedgehog by Iurieph](https://commons.wikimedia.org/wiki/File:Small_Hedgehog.jpg) ·
[Deer by Swethasakthivel](https://commons.wikimedia.org/wiki/File:Deer_forest.jpg) ·
[Rabbits by Mathias Appel](https://commons.wikimedia.org/wiki/File:European-rabbits-1006621.jpg) ·
[Badgers and fox by John Campbell](https://commons.wikimedia.org/wiki/File:Badgers_and_fox_foraging.jpg) ·
[Red squirrel by Wilfredor](https://commons.wikimedia.org/wiki/File:Red_squirrel_on_a_branch%2C_Quebec_City.jpg)

</details>
