# Dependency and licence review

Reviewed for the initial implementation on 2026-12-09. The project is MIT-licensed.

**Result:** every runtime dependency is under a permissive licence (MIT, Apache-2.0, BSD-3-Clause,
SIL OFL 1.1 for the bundled font, public domain for SQLite). All are compatible with distributing
this project under MIT. Redistributing binaries requires shipping the third-party notices listed
below (MIT, Apache-2.0, BSD and OFL all require keeping their notices); every release archive does,
see [Binary releases](#binary-releases). No dependency is copyleft.

## Runtime: inspection engine (`SqliteHealthStudio.Core`)

| Package | Version | Licence | Notes |
|---|---|---|---|
| Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core | 11.0.1 | MIT | ADO.NET provider, maintained by the .NET team (EF Core repository). Targets net10.0. |
| SQLitePCLRaw.bundle_e_sqlite3, .config.e_sqlite3, .core, .provider.e_sqlite3 | 3.0.5 | Apache-2.0 | P/Invoke layer. Apache-2.0 is compatible with MIT for use and redistribution; keep its licence text and any NOTICE when shipping binaries. |
| SQLite (native `e_sqlite3`, SQLite 3.54.1) | 3.54.1 | Public domain ("SQLite is Public Domain", package `LICENSE.txt`); packaging by SourceGear | Replaces `SQLitePCLRaw.lib.e_sqlite3` from SQLitePCLRaw 3.x on. Pinned in `Directory.Packages.props` so the engine does not fall back to the 3.53.4 that bundle 3.0.5 asks for. SQLite's public-domain dedication places no conditions on use. |

`SqliteHealthStudio.Reports` adds no packages (it uses `System.Text.Json` from the .NET runtime, MIT).

## Runtime: desktop application (`SqliteHealthStudio.App`)

| Package | Version | Licence | Notes |
|---|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Win32, Avalonia.X11, Avalonia.Native, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.HarfBuzz, Avalonia.Skia, Avalonia.Remote.Protocol | 12.2.1 | MIT | UI framework. |
| Avalonia.Fonts.Inter | 12.2.1 | MIT (package); the Inter font is SIL Open Font License 1.1 | OFL permits bundling and redistribution with software; the font may not be sold on its own. |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause (ANGLE) | Windows OpenGL ES backend (`av_libglesv2.dll`). **Resolved for v0.1.0:** the package's nuspec declares `<license type="file">LICENSE</license>`, and that file is ANGLE's BSD-3-Clause licence ("Copyright 2018 The ANGLE Project Authors"). Built from AvaloniaUI/angle (commit `1c89805` per the nuspec). The file is reproduced in `THIRD-PARTY-NOTICES.txt`. |
| SkiaSharp, SkiaSharp.NativeAssets.* | 3.119.4 | MIT (Skia: BSD-3-Clause) | Rendering. |
| HarfBuzzSharp, HarfBuzzSharp.NativeAssets.* | 8.3.1.3 | MIT (HarfBuzz: "Old MIT") | Text shaping. |
| MicroCom.Runtime | 0.11.7 | MIT | COM interop used by Avalonia. |
| Tmds.DBus.Protocol | 0.94.1 | MIT | D-Bus on Linux. |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | `ObservableObject` and relay commands. |

### Build-time telemetry: Avalonia.BuildServices

`Avalonia.BuildServices` 12.0.0 (MIT) comes in transitively with Avalonia. It is a **build-time**
MSBuild component, not part of the running application, and sends anonymous build telemetry
(project type, target framework, Avalonia version, OS, IDE or CI, a random machine id; no source,
paths or user names, according to its package description). It can be turned off with
`AVALONIA_TELEMETRY_OPTOUT=1`. Its description says Avalonia's *Community and trial* commercial
licences do not allow opting out, but that "a build with no Avalonia licence at all is always free to
opt out". This project uses Avalonia only under MIT, without any Avalonia licence, so opting out is
permitted; CI sets the variable and the README tells contributors how.

## Binary releases

Reviewed on 2026-12-10 for v0.1.0, which ships self-contained binaries of the desktop app and the
CLI for Windows x86-64, Linux x86-64 and macOS arm64.

- **What the archives contain.** The `dotnet publish --self-contained` output of both programs in
  one folder: the .NET 10 runtime (from the `Microsoft.NETCore.App.Runtime.<rid>` pack, MIT, with
  the runtime's own third-party notices for the code it includes, such as zlib-ng, Brotli and
  MsQuic), the packages listed above that have runtime or native assets for the target, and their
  native libraries: `e_sqlite3` (SQLite, public domain), `libSkiaSharp` (Skia, BSD-3-Clause, plus
  the notices of the libraries Skia links, such as FreeType, libpng, libjpeg-turbo, zlib and
  expat), `libHarfBuzzSharp` (HarfBuzz, "Old MIT"), `av_libglesv2.dll` (ANGLE, BSD-3-Clause,
  Windows only) and `libAvaloniaNative.dylib` (MIT, macOS only). Build-only packages such as
  `Avalonia.BuildServices` and the test packages are not included.
- **Notices file.** Every archive contains `THIRD-PARTY-NOTICES.txt`, generated in CI by
  [`scripts/third-party-notices.sh`](../scripts/third-party-notices.sh) from the restored
  `project.assets.json` of the app and the CLI for the three release RIDs. For each package with
  runtime or native assets it reproduces the licence and notice files the package contains
  (`LICENSE*`, `THIRD-PARTY-NOTICES*`, the nuspec licence file). Packages that only state an SPDX
  expression (Avalonia, Microsoft.Data.Sqlite, SQLitePCLRaw, MicroCom, Tmds.DBus.Protocol,
  CommunityToolkit.Mvvm and others) are listed with their nuspec copyright line, followed by the
  standard licence text from [`licenses/`](../licenses) (MIT, Apache-2.0); any other expression
  stops the script, so a new licence must be reviewed here first. It also adds the `LICENSE.TXT`
  and `THIRD-PARTY-NOTICES.TXT` of the .NET runtime packs, and the SIL Open Font License of the
  Inter font embedded in `Avalonia.Fonts.Inter` ([`licenses/Inter-OFL-1.1.txt`](../licenses/Inter-OFL-1.1.txt),
  from rsms/inter). On 2026-12-10 the file covered 29 packages and the runtime packs for 10.0.15.
- **SQLitePCLRaw and Apache-2.0.** No NOTICE file ships in the SQLitePCLRaw packages; the
  Apache-2.0 text and their copyright lines are included. The project does not modify them.
- **Packaging.** [`scripts/package-release.sh`](../scripts/package-release.sh) refuses a notices
  file without the .NET runtime, SQLite, ANGLE, Skia and Inter sections, and builds the archives
  reproducibly (sorted entries, fixed timestamps, owner 0, explicit modes). CI runs it on every
  push and pull request and checks that a second run gives the same `SHA256SUMS`.
- **Signing.** The binaries are not code-signed or notarized. An unsigned single-file build of the
  desktop app was quarantined by Microsoft Defender during testing, so the release uses the
  regular multi-file layout.

## Test and tooling only (not distributed)

| Package | Version | Licence | Use |
|---|---|---|---|
| xunit.v3 (and its .assert, .common, .core, .extensibility.core, .runner packages) | 4.0.4 | Apache-2.0 | test framework |
| Microsoft.Testing.Platform and extensions | (locked) | MIT | test runner; telemetry opt out with `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` |
| Avalonia.Headless, Avalonia.Headless.XUnit | 12.2.1 | MIT | headless UI tests and screenshot rendering |

Exact versions of every transitive package are in the `packages.lock.json` file of each project;
CI restores in locked mode.

## GitHub Actions

`actions/checkout`, `actions/setup-dotnet`, `actions/upload-artifact` and
`actions/download-artifact` (all MIT), pinned to commit SHAs and updated by Dependabot. The
artifact actions pass the release builds and the notices file between CI jobs.

## Repository content

- Source code, documentation and the JSON schema: original work under MIT.
- `examples/demo.sqlite`: synthetic, generated by `tools/SqliteHealthStudio.DevTools`
  (`DemoDatabase.cs`). Names such as "Member 0001", titles and authors are generated from row
  numbers; e-mail addresses use the reserved `example.invalid` domain. No real personal data.
- `docs/screenshots/*.png`: rendered from this application's own UI with Avalonia's headless
  platform and Skia, inspecting the synthetic demo database. They show the Inter font (OFL) as
  rendered text; no third-party artwork or logos.
- "SQLite" is used only to name the file format the tool reads; no SQLite logo or branding is
  included.

## MIT compatibility summary

| Licence | Found in | Compatible with MIT distribution | Obligation |
|---|---|---|---|
| MIT | Avalonia, SkiaSharp, HarfBuzzSharp, Microsoft.Data.Sqlite, CommunityToolkit.Mvvm, others | yes | keep copyright and licence notice |
| Apache-2.0 | SQLitePCLRaw (runtime), xunit (tests only) | yes | keep licence and NOTICE; state changes if modified (none are) |
| BSD-3-Clause | Skia, ANGLE (native code) | yes | keep notice; no endorsement |
| SIL OFL 1.1 | Inter font | yes, as a bundled font | keep the font licence; do not sell the font alone |
| Public domain | SQLite | yes | none |

## Re-checking

```console
dotnet list package --include-transitive
```

The licence of each package is in its `.nuspec` (`<license type="expression">` or a licence file).
Update this page whenever a `packages.lock.json` changes.
