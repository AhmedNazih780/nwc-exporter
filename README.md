# NWC Exporter

Export 3D views from many Revit models to Navisworks NWC files, from one window, without opening Revit yourself.

**[Download NWC Exporter 2.1.1 (zip)](https://github.com/AhmedNazih780/nwc-exporter/raw/main/download/NwcExporter-2.1.1.zip)**

![NWC Exporter with a list of models on the left, their 3D views in the middle and export settings on the right](screenshot.png)

## What it does

- Reads the 3D views of all your models into one list.
- Lets you choose which views to export from each model.
- Filters views by name across all models, or ticks them automatically by words such as NAVIS or NWC.
- Starts Revit hidden in the background, exports, and closes it when the work is done.
- Saves your model and view list to a file that teammates can load.

## Requirements

- Windows 10 or 11, 64-bit
- Revit 2022 to 2027, installed in the default folder under Program Files
- Autodesk's Navisworks NWC Export Utility for the same Revit version
- Models on your PC or a network folder. Models on Autodesk cloud (ACC) and Revit Server are not supported.

## Install

1. Download [NwcExporter-2.1.1.zip](https://github.com/AhmedNazih780/nwc-exporter/raw/main/download/NwcExporter-2.1.1.zip).
2. Right-click the zip, choose **Properties**, and tick **Unblock** if it is there.
3. Extract the whole zip and run `install.bat`. No administrator rights are needed.

Windows may warn you because the files are not digitally signed. The full source code is in the [source](source) folder, here and inside the zip.

SHA-256 of the zip: `40f679baab97970cc7b9347d35f81e2449f25fa1c8801c11c624815eb428381c`

## Use

1. Open **NWC Exporter** from the desktop and add your models.
2. Click **Read 3D views**. The first time, Revit asks about an unsigned add-in: choose **Always Load**.
3. Tick the views you want from each model.
4. Choose the output folder and click **Export**.

If it stays on "Starting" for long, click **Show Revit**. Revit may be waiting for an answer.

## Good to know

- Your models are not changed. Workshared models are opened detached and nothing is saved back.
- An NWC file with the same name in the output folder is replaced.
- Revit links are left out unless you turn on **Include Revit links**.
- Revit still uses a license and memory while it runs in the background.
- The program sends nothing over the internet.

## What has been tested

| Revit version | Status |
| --- | --- |
| 2025 | Used for real exports |
| 2022, 2023, 2024, 2026, 2027 | Builds without errors, not yet run in Revit |

Try one small model and check the NWC before you use it on real work. If you try it on another version, please [open an issue](../../issues) and say how it went. Do not post project names or files.

## Build it yourself

You need the .NET 10 SDK. From the `source` folder:

```
dotnet build Desktop -c Release
dotnet build RevitRunner -c Release -p:RevitYear=2025
```

Change `RevitYear` for each version from 2022 to 2027.

## Uninstall

Close NWC Exporter and Revit, then run `uninstall.bat`. Saved settings stay in `%AppData%\BackgroundNwcExport`.

---

Provided as is, without warranty. This is an independent tool. It is not made or endorsed by Autodesk. Autodesk, Revit and Navisworks are trademarks of Autodesk, Inc.
