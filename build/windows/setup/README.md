# OpenDevelop-setup.exe

The Windows installer and updater, built once and signed once; `dist.ps1` and `release.yml` copy it and
never rebuild it. Source and build steps: <https://github.com/lextudio/opendevelop-setup>. Design:
[doc/technotes/windows-setup.md](../../../doc/technotes/windows-setup.md).

| | |
|---|---|
| Source commit | `opendevelop-setup` 31ceb1f (reproduce with `dotnet publish -c Release -r win-x64`) |
| SHA-256 (unsigned build) | `021357e8134fcf629194fd604e06af2c24d3c3dc6ea22b4fd0559088c618ad57` |
| SHA-256 (signed file) | `AD9E6690C93458EBE869D3A17871F3D70A6E325A330CDAEBA8C32CB4DC1A7B49` |
| Status | signed (SHA-256, RFC 3161 timestamp from DigiCert), 2026-12-16 |

The unsigned hash identifies the build output; the signed file differs by the signature. Update the signed
hash in the same commit as any new signed binary.
