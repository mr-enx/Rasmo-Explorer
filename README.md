# Rasmo Explorer

**A Windows file manager with a built-in board view**  
Created by [Benyamin Mehrabifar · Genius-Programmer.com](https://Genius-Programmer.com)

**[Download Rasmo Explorer v1.3.0 for Windows x64](https://github.com/mr-enx/Rasmo-Explorer/releases/download/v1.3.0/RasmoExplorer-v1.3.0-windows-x64.zip)** · [All releases](https://github.com/mr-enx/Rasmo-Explorer/releases) · [Build from source](#build-from-source)

Open a folder in Rasmo and you’ll recognize the tabs, address bar, file list and thumbnails from Windows File Explorer. Choose **View → Board** and that same folder becomes a zoomable workspace.

[![From a familiar file list to dragging a video onto the board and playing it](preview.gif)](https://raw.githubusercontent.com/mr-enx/Rasmo-Explorer/main/Rasmo-Explorer.mp4)

**[Download the full 73-second demo with sound effects and music (MP4)](https://raw.githubusercontent.com/mr-enx/Rasmo-Explorer/main/Rasmo-Explorer.mp4)** · [Creator’s website](https://Genius-Programmer.com)

[View the one-page feature comparison](overview.png)

## Run or install on Windows

1. Download the Windows x64 ZIP from [Rasmo Explorer v1.3.0](https://github.com/mr-enx/Rasmo-Explorer/releases/tag/v1.3.0).
2. Extract the entire ZIP and run `RasmoExplorer.exe` with its dependencies in the extracted folder.
3. To install Rasmo for your Windows account and register it for folders and drives, choose **⋯ → Install** in the app.

The document editor requires Microsoft Edge WebView2 Runtime. ZIP and RAR operations use WinRAR. The optional File Locksmith shortcut requires PowerToys.

## Build from source

The [v1.3.0 source](https://github.com/mr-enx/Rasmo-Explorer/tree/v1.3.0) matches the published release. The main branch includes subsequent development.

On Windows x64, install the .NET SDK, Windows 10 or 11 SDK with Windows metadata, and Node.js with npm. The build uses the Windows .NET Framework 4.x assemblies. The first build downloads the editor and preview dependencies.

Run these commands in PowerShell with Git installed.

```powershell
git clone https://github.com/mr-enx/Rasmo-Explorer.git
Set-Location Rasmo-Explorer
powershell.exe -NoProfile -File .\explorer\build.ps1
.\explorer\dist\RasmoExplorer.exe
```

## From a folder to a film project

In the demo, the Final cut folder already contains a soundtrack. I drag a video from another folder onto the board. Rasmo copies it into Final cut, where I can resize its card and press play. The audio file sits just below it, with its own waveform and playback controls.

I put both files in a frame and leave a note beside each. Later I can search for `beat` to find “Fade out on the last beat,” even though the audio file is named `Glow.wav`.

![Video, music and editing notes together in a frame](board.png)

## What you can do in Rasmo

| Time | Workflow |
| --- | --- |
| 0:00 | See which everyday tasks you can do in Rasmo and where it connects to existing tools. |
| 0:09 | Browse folders, sort files and switch between details, thumbnails and Board. |
| 0:18 | Drag a clip into a project, resize its card and play video and music on the board. |
| 0:36 | Organize files on a whiteboard with frames and notes. Search filenames and board text. |
| 0:47 | Write a formatted document in the folder, save locally and export a Word file (.docx). |
| 0:52 | Preview SVG artwork and GLB models side by side. |
| 0:56 | Arrange and resize image cards, annotate a layout and export the composition as PNG. |
| 1:00 | Check which apps are using a file. The separate File Locksmith command opens PowerToys. |
| 1:03 | Compress or extract ZIP and RAR archives through an installed copy of WinRAR. |

![A project brief in the built-in document editor](document.png)

## A proposal for Windows File Explorer

I’d love to see Microsoft offer Board alongside Details and Icons in Windows File Explorer. When I reopen a project, I want to see which clip goes with which track and where I planned to make the cut. A folder can hold those decisions alongside the files.

[What would you put on your board?](https://github.com/mr-enx/Rasmo-Explorer/issues/new)

Rasmo Explorer is an independent project. The walkthrough uses Rasmo screen captures with animated cursor movements and media playback.
