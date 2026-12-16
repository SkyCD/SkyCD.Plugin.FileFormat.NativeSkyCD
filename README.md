[![License](https://img.shields.io/github/license/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD?style=flat-square)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/releases)
[![Build status](https://img.shields.io/github/actions/workflow/status/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/nuget.yml?branch=main&style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/actions/workflows/nuget.yml?branch=main)
[![Downloads](https://img.shields.io/github/downloads/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/total?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/releases)
[![SkyCD v3.0+](https://img.shields.io/badge/SkyCD-v3.0%2B-blue?style=flat-square)](https://github.com/SkyCD/SkyCD/releases)

# Native SkyCD Format

SkyCD keeps its catalogs in its own Advanced Format file (`.ascd`). This plugin teaches SkyCD to open
those files, including catalogs written by older SkyCD versions (format 1.0 and 2.0), and to save your
catalog back in format 2.0, where each entry's properties are stored as JSON. Once the plugin is
installed, `.ascd` files show up in SkyCD's Open dialog and in the list of formats you can save to.

![SkyCD Options window with the Native SkyCD Format plugin loaded](.github/images/SkyCD.Plugin.FileFormat.NativeSkyCD-options.png)

## Installation

### From the SkyCD marketplace (recommended)

1. Open SkyCD and go to **Options → Plugins**.
2. Search for "Native SkyCD Format" in the marketplace and choose **Install**.
3. SkyCD activates the plugin; restart is not required.

### Manual installation

1. Download the latest `SkyCD.Plugin.FileFormat.NativeSkyCD.<version>.nupkg` from the
   [releases page](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/releases).
2. A `.nupkg` file is a ZIP archive: extract it into a new folder under your SkyCD plugin folder
   (set under **Options → Plugins → Plugin folder**).
3. In **Options → Plugins**, rescan the plugin folder if SkyCD does not pick the plugin up.

The same package is published to the SkyCD GitHub Packages feed; the marketplace feed lists every
released version, so the marketplace route is the simplest one.

## Usage

1. After installing, open **Options → Plugins → Installed & Marketplace** and confirm that
   *Native SkyCD Format* is enabled.
2. Choose **File → Open** (`Ctrl+O`). The file type filter now offers *SkyCD Advanced Format*
   with the `.ascd` extension; pick a catalog such as `My Music.ascd`.
3. The entries appear in the usual SkyCD browser and details grid — folders, media, files and
   network resources with their names, sizes and properties. Folders expand like any other catalog.
4. Edit the catalog, then choose **File → Save as** (`F12`) and keep the *SkyCD Advanced Format*
   type. SkyCD suggests `catalog.ascd` and writes it in format 2.0.
5. Before saving, SkyCD reports any entry property that an older SkyCD reader could not understand,
   so you know what the saved file will not carry back.

Opening a format 1.0 catalog converts its historical entry kinds (folder, media, network resource)
and its property values into the current catalog model. If a value cannot be represented without
losing data, SkyCD tells you the line number and the property instead of guessing.

## Contributing

- Report bugs and request features through [GitHub Issues](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/issues).
- To fix a bug or add a feature, fork the repository and open a pull request against `main`.
- Development setup: .NET 10; check out [SkyCD](https://github.com/SkyCD/SkyCD) at `main`
  under `.host/SkyCD` (or point the MSBuild property `SkyCDHostRoot` at that checkout);
  restore requires access to the SkyCD GitHub Packages feed.
- Build and test: `dotnet build SkyCD.slnx -c Release` and `dotnet test SkyCD.slnx -c Release --no-build`.

The current project targets .NET 10 and uses the published SkyCD SDK. The original Visual Basic
implementation remains available in the repository history and the historical releases.

NativeSkyCD is distributed under the [MIT license](LICENSE).