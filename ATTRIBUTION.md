# Attribution

DLSS Swapper LLE is an unofficial fork of
[DLSS Swapper](https://github.com/beeradmoore/dlss-swapper), created by beeradmoore
and developed by its contributors. It is based on upstream `v1.2.5.0`
(`4c58e1969ea39b35f21754e4f81e4e3baed5f8ca`).

The multi-game selection and batch-update foundation comes from
RafaelHGOliveira's [PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).
LLE extends that contribution with simultaneous updates across games,
one-click latest-version selection, and copyable or exportable result reports.

Later upstream contributions include scan and loading fixes, Japanese and
Hebrew translations, DLL catalog updates through DLSS `310.9.16.0`, Ray
Reconstruction Preset F, and `v1.2.7.0`–`v1.2.8.0` updates covering Frame
Generation Preset C, Epic Games Store v2 and local cover caching, preset
translation fixes, Ubisoft Connect title fallback, and signed manifest checks.
Their sources are listed in
[upstream imports and adaptations](docs/COMMITS.md#upstream-imports-and-adaptations).

## Third-party libraries

- **Windows:** SkiaSharp, FuzzySharp, Google.Protobuf, ValveKeyValue, WinUI.TableView, System.Drawing.Common, System.Management, SQLite-net, SourceGear.sqlite3, and the NSIS FindProcDLL plugin.
- **Linux:** Avalonia, SkiaSharp, HarfBuzzSharp, .NET Runtime, SQLite-net, SourceGear.sqlite3, osslsigncode, OpenSSL, Zstandard, and zlib.

The project retains the [GNU GPL version 3 license](LICENSE), upstream copyright
notices, and contributor credit. Third-party licenses and acknowledgements are
included in the source tree and application packages.
