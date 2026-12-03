# Bundled fonts

These fonts ship with OpenDevelop and are registered at startup by
`FontService.RegisterApplicationFonts` (`src/Main/Base/Project/Services/FontService.cs`). The
LibreWPF `ApplicationFonts` API adds this directory to the default font lookup, so both
`Fonts.SystemFontFamilies` and a plain family name resolve them; no OS installation is required.

| Directory | Family | Version | Files | Use |
|---|---|---|---|---|
| `OpenMono` | `OpenMono` | 1.001 | Regular, Bold, Italic, BoldItalic (Normal width) | code editor, output, decompiler |
| `OpenMonoNerd` | `OpenMono Nerd` | 1.001 | Regular, Bold, Italic, BoldItalic | terminal |
| `MapleMonoCN` | `Maple Mono CN` | 7.9 | Regular, Bold, Italic, BoldItalic | CJK fallback for the built-in OpenMono defaults |

Only the Normal width and the four upright/italic faces are vendored. The upstream release also
contains 90 styles and the Kinky/Condensed widths; they are intentionally not shipped.

Source: <https://github.com/anomalyco/openmono/releases/tag/v1.001> (OpenMono 1.001, 2026-11-28).

Licence: SIL Open Font License 1.1. `OpenMono/OFL.txt` and `OpenMonoNerd/OFL.txt` are the upstream
copies. `OpenMonoNerd/licenses/` carries the 16 icon-set licences required by the Nerd Fonts
patches; keep every file with the font.

Maple Mono CN is the unchanged, unhinted, non-Nerd v7.9 release from
<https://github.com/subframe7536/maple-font/releases/tag/v7.9>; the release ZIP SHA-256 is
`d41cb72721e99cfe4fbd1a7b0f182a013457de46aa612018f924dd024699d3b9`.
`MapleMonoCN/OFL.txt` is the release's licence and copyright notice. The CJK source is Resource Han
Rounded, itself derived from Source Han Sans; their upstream licence and attribution notices are
also included beside it. The Maple CN font does not supply Korean glyphs.
The added upstream notice snapshots come from Resource Han Rounded commit
`be90fee7a031c1297da5a260ccfb91756088d51c` and Source Han Sans commit
`a4f7cf94edfb9d7ffbdfc4841de276358bd7e0f2`; these record the notice sources, not a claim that
those commits were used to build Maple v7.9.

Rules:

- Do not add a second copy under `LibreWPF/Fonts`; the registration points at this directory.
- `data/` is mirrored into every payload (`dist.ps1`, `build/macos/build-application-bundle.sh`,
  `build/linux/build-application-payload.sh`); do not copy these files per AddIn.
- A new AddIn must not hardcode `Consolas`, `Menlo` or `OpenMono`; ask `IFontService` for the role
  default. See `doc/technotes/typography.md`.
