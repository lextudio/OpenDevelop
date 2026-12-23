"""Collects the IDE's files for a platform without a desktop: the managed ones of the last desktop build.

    stage_ide.py <repository> <output folder> [--configuration Debug] [--without AddIns/Misc/Chat data/fonts ...]

The output folder is replaced. It gets the application's assemblies at its root, data/ and AddIns/.
"""
import argparse
import os
import shutil
import sys

# Programs and libraries of the desktop, and what only its processes use.
FILES = (".pdb", ".exe", ".dylib", ".so", ".xml.gz")
FOLDERS = {"runtimes", "ref", "wwwroot.br", "CliclickSharp"}
ADDINS = {"AddIns/LanguageServices", "AddIns/Debugger/android", "AddIns/Debugger/ios"}
ADDIN_FOLDERS = {"Host", "MicrosoftHost", "fsautocomplete", "net10.0", "net10.0-windows"}


def is_wanted(name):
    if name.endswith(FILES) or name.startswith("CliclickSharp"):
        return False
    # The translated messages of the libraries: hundreds of megabytes that the IDE does not show.
    return not (name.endswith(".resources.dll") and name.startswith(("Microsoft.", "System.")))


def copy(source, target, skip):
    """Copies a tree. skip gets the path of each folder below source, with slashes."""
    for root, folders, files in os.walk(source, followlinks=True):
        relative = os.path.relpath(root, source).replace(os.sep, "/")
        relative = "" if relative == "." else relative + "/"
        folders[:] = [folder for folder in folders if folder not in FOLDERS and not skip(relative + folder)]
        for name in filter(is_wanted, files):
            os.makedirs(os.path.join(target, relative), exist_ok=True)
            shutil.copy2(os.path.join(root, name), os.path.join(target, relative, name))


def stage(repository, output, configuration="Debug", without=()):
    built = os.path.join(repository, "src/Main/SharpDevelop/bin", configuration, "net11.0-windows")
    list_file = os.path.join(built, "OpenDevelop.host-assemblies.txt")
    if not os.path.exists(list_file):
        sys.exit(f"{built} has no complete desktop build of the IDE. Build it first: ./build.ps1 all")
    marker = os.path.join(output, ".staged")
    if os.path.isdir(output) and os.listdir(output) and not os.path.exists(marker):
        sys.exit(f"{output} is not a folder of this script; it is not replaced.")
    shutil.rmtree(output, ignore_errors=True)
    os.makedirs(output)
    open(marker, "w").close()

    excluded = {path.rstrip("/") for path in without} | ADDINS
    copy(built, output, lambda path: path in ("AddIns", "data", "RoslynHost") or path in excluded)
    copy(os.path.join(repository, "data"), os.path.join(output, "data"), lambda path: "data/" + path in excluded)
    copy(os.path.join(repository, "AddIns"), os.path.join(output, "AddIns"),
         lambda path: "AddIns/" + path in excluded or os.path.basename(path) in ADDIN_FOLDERS)

    # The shell's own assemblies are loaded from the root, never from an add-in's folder.
    with open(list_file, encoding="utf-8-sig") as file:
        shell = set(file.read().split())
    for root, _, files in os.walk(os.path.join(output, "AddIns")):
        for name in files:
            library = name.replace(".resources.dll", ".dll")
            if (library in shell or library.startswith("OpenAvalon.")) and os.path.exists(os.path.join(output, library)):
                os.remove(os.path.join(root, name))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("repository")
    parser.add_argument("output")
    parser.add_argument("--configuration", default="Debug")
    parser.add_argument("--without", nargs="*", default=[], metavar="FOLDER", help="more folders to leave out, such as add-ins that the platform cannot run")
    arguments = parser.parse_args()
    stage(os.path.abspath(arguments.repository), os.path.abspath(arguments.output), arguments.configuration, arguments.without)
