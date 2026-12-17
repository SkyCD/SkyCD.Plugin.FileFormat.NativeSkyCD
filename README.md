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

## Opening a catalog

Choose **File → Open...** (`Ctrl+O`), set the file type list to **SkyCD Advanced Format** and pick
a catalog such as `My Music.ascd`. To write a catalog back, choose **File → Save as...** (`F12`)
and keep the **SkyCD Advanced Format** type.

## What this plugin supports

Opening an `.ascd` catalog:

- **Format versions**: format 1.0 and 2.0 files open. Opening a format 1.0 catalog converts its
  historical entry kinds (folder, media, network resource) and its property values into the current
  catalog model.
- **Entries**: folders, files, media (discs), network folders and network resources, each with the
  name, size, parent, status and custom properties recorded in the file. Entries that store only a
  full path are rebuilt into the folder tree they describe.
- **Catalog metadata**: tag and location definitions ride in an optional metadata line, and the
  plugin loads them with the catalog.
- **Broken files**: a file that cannot be read produces an error message instead of a half imported
  catalog. When an entry or property is at fault, the error names the line involved.

Saving an `.ascd` catalog:

- SkyCD writes format 2.0: every entry with its name, path, kind, parent, size, status and
  properties stored as JSON, plus the catalog metadata line.
- Before the file is written, SkyCD reports entry properties the format cannot store unchanged and
  property names that an older SkyCD reader could confuse with another property, so you know what
  the saved file will not carry back.

Not supported:

- **Other format versions**: a file whose header names a version other than 1.0 or 2.0 is rejected.
- **Property values outside JSON**: a value the format cannot store as JSON is saved as plain text
  and listed in the save warning.

## Contributing

- Report bugs and request features through [GitHub Issues](https://github.com/SkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD/issues).
- To fix a bug or add a feature, fork the repository and open a pull request against `main`.
- Development setup: the current .NET SDK; check out [SkyCD](https://github.com/SkyCD/SkyCD) at `main`
  under `.host/SkyCD` (or point the MSBuild property `SkyCDHostRoot` at that checkout);
  restore requires access to the SkyCD GitHub Packages feed.
- Build and test: `dotnet build SkyCD.Plugin.FileFormat.NativeSkyCD.slnx -c Release` and `dotnet test SkyCD.Plugin.FileFormat.NativeSkyCD.slnx -c Release --no-build`.

The current project builds with the current .NET SDK and uses the published SkyCD SDK. The original Visual Basic
implementation remains available in the repository history and the historical releases.

NativeSkyCD is distributed under the [MIT license](LICENSE).