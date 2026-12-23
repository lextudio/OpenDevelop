"""Copies the managed files of the IDE's WPF design host, without those that the package of the launcher has itself.

    stage_design_host.py <Host folder of the WpfDesign add-in> <output folder>
"""
import os
import shutil
import sys

# WPF, and stand-ins for libraries of Windows. ProGPU.* are leftovers of an older version in a folder that was built more than once.
IN_PACKAGE = ("OpenAvalon.", "Presentation", "ProGPU", "System.", "WindowsBase.")
WINDOWS = {"user32.dll", "kernel32.dll", "gdi32.dll", "gdiplus.dll", "shell32.dll", "uxtheme.dll", "dwmapi.dll", "comdlg32.dll"}

source, output = sys.argv[1:]
os.makedirs(output, exist_ok=True)
copied = [name for name in sorted(os.listdir(source))
          if name.endswith(".dll") and not name.startswith(IN_PACKAGE) and name not in WINDOWS]
if "WpfDesign.SurfaceHost.dll" not in copied:
    sys.exit(f"{source} has no design host. Build the WPF designer first: ./build.ps1")
for name in copied:
    shutil.copy2(os.path.join(source, name), output)
print(len(copied), "assemblies of the design host")
