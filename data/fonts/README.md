# Bundled fonts

The font files are not kept in git. They come from the `LeXtudio.Fonts.*` packages, which
[lextudio/fonts](https://github.com/lextudio/fonts) builds from the unmodified upstream releases (pinned by
URL and SHA-256) and publishes to the lextudio GitHub Packages feed. Building the host
(`src/Main/SharpDevelop/SharpDevelop.csproj`, target `PlaceBundledFonts`) writes them into the
subdirectories here; `.gitignore` excludes those.

At startup `FontService.RegisterApplicationFonts` (`src/Main/Base/Project/Services/FontService.cs`) adds
this directory to LibreWPF's default font lookup (`ApplicationFonts`), so both `Fonts.SystemFontFamilies`
and a plain family name resolve them; no OS installation is required.

| Directory | Family | Package | Use |
|---|---|---|---|
| `OpenMono` | `OpenMono` | `LeXtudio.Fonts.OpenMono` (OpenMono 1.001) | code editor, output, decompiler |
| `OpenMonoNerd` | `OpenMono Nerd` | `LeXtudio.Fonts.OpenMonoNerd` (OpenMono Nerd 1.001) | terminal |
| `MapleMonoCN` | `Maple Mono CN` | `LeXtudio.Fonts.MapleMonoCN` (Maple Mono CN 7.9, unhinted, non-Nerd) | CJK fallback for the built-in OpenMono defaults |

Each directory holds the Regular, Bold, Italic and BoldItalic faces and the upstream licence files:
`OFL.txt` for OpenMono and OpenMono Nerd, the 16 Nerd Fonts icon-set licences in `OpenMonoNerd/licenses/`,
and for Maple Mono CN its release `LICENSE.txt` plus the Resource Han Rounded and Source Han Sans
notices. Keep every file with the fonts. Sources, hashes and licence details are in the lextudio/fonts
README. Maple Mono CN does not supply Korean glyphs.

Rules:

- To take a newer font or package, move its `PackageVersion` in `Directory.Packages.props` and run
  `sync-openavalon-feed.ps1`. A font package depends on ProGPU.Text at least the version it was built with,
  so it cannot be newer than `ProGpuPackageVersion`.
- Do not add a second copy under `LibreWPF/Fonts`; the registration points at this directory.
- `data/` is mirrored into every payload (`dist.ps1`, `build/macos/build-application-bundle.sh`,
  `build/linux/build-application-payload.sh`) after the host is built; do not copy these files per AddIn.
- A new AddIn must not hardcode `Consolas`, `Menlo` or `OpenMono`; ask `IFontService` for the role
  default. See `doc/technotes/typography.md`.
