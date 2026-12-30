# Attribution

DLSS Swapper LLE is an unofficial fork of
[DLSS Swapper](https://github.com/beeradmoore/dlss-swapper), created by beeradmoore
and developed by its contributors. It is based on upstream `v1.2.5.0`
(`4c58e1969ea39b35f21754e4f81e4e3baed5f8ca`).

The multi-game selection and batch-update foundation comes from
RafaelHGOliveira's [PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).
LLE extends that contribution with simultaneous updates across games,
one-click latest-version selection and copyable or exportable result reports.

Later upstream contributions include the adapted scan-loading/UI-thread fix,
Japanese and Hebrew translations, DLL catalog updates (updated through DLSS
`310.9.16.0` in `v1.0.2`), Ray Reconstruction Preset F, and `v1.2.7.0`–`v1.2.8.0`
parity imports (DLSS FG Preset C PR #961, Epic Games Store v2 & local image
cache PRs #978/#987, preset translation fix PR #983, Ubisoft Connect
`uplay_install.state` fallback PR #991, and ECDSA manifest signature verification
PR #992). Their sources are listed in
[upstream imports and adaptations](docs/COMMITS.md#upstream-imports-and-adaptations).

Additional third-party libraries used across LLE:

- **Windows:** MIT-licensed `SkiaSharp` (replacing `SixLabors.ImageSharp` for cover resizing; includes bundled third-party notices), `FuzzySharp`, `Google.Protobuf`, `ValveKeyValue`, `WinUI.TableView`, `System.Drawing.Common`, `System.Management`, `SQLite-net` (`sqlite-net-e`), `SourceGear.sqlite3`, and the NSIS `FindProcDLL` plugin (`package/NSIS/FindProcDLL-LICENSE.txt`).
- **Linux:** `Avalonia`, `SkiaSharp`, `HarfBuzzSharp`, `.NET Runtime`, `SQLite-net` (`sqlite-net-e`) and `SourceGear.sqlite3` (for read-only Lutris `pga.db` discovery), plus bundled `osslsigncode` (GPL-3.0+ with OpenSSL linking exception), OpenSSL (`libssl3t64`), Zstandard (`libzstd1`), and zlib (`zlib1g`).

The project retains the [GNU GPL version 3 license](LICENSE), upstream copyright
notices and contributor credit. Third-party licenses and acknowledgements are
included in the source tree and application packages.
