"""Makes ide.tar for the page: the IDE's files of the last desktop build, with Services and Samples, changed by the Patcher.

    pack_ide.py <ide.tar> [--configuration Release] [--ide-source <another checkout whose desktop build is used>]

Needs the page (Page/out), as its runtime has some of the assemblies already, and Services and Patcher, built for Release.
"""
import argparse
import os
import re
import shutil
import subprocess
import sys

BROWSER = os.path.dirname(os.path.abspath(__file__))
LAUNCHERS = os.path.dirname(BROWSER)
REPOSITORY = os.path.dirname(os.path.dirname(os.path.dirname(LAUNCHERS)))
sys.dont_write_bytecode = True
sys.path.insert(1, os.path.join(LAUNCHERS, "Shared"))
import archive  # noqa: E402
import hide_entries  # noqa: E402
import il_only  # noqa: E402
import stage_ide  # noqa: E402

SERVICES = "OpenDevelop.Launchers.Browser.Services.dll"
DESIGN_HOST = "OpenDevelop.Launchers.Browser.DesignHost.dll"
# The WPF design host. stage_ide.py leaves hosts out.
HOST = "AddIns/DisplayBindings/WpfDesign/Host"
LEFT_OUT = [
    # They run other programs.
    "AddIns/Misc/AndroidSdkManager", "AddIns/Misc/Chat", "AddIns/Misc/DeviceManager", "AddIns/VersionControl", "bin/Tools",
    "AddIns/BackendBindings/CSharpBinding/Interactive",
    # Their designers' hosts do not run in a page: forms open as text.
    "AddIns/BackendBindings/BlueprintBinding", "AddIns/DisplayBindings/FormsDesigner",
    # The page has its own.
    "data/fonts",
]
# Its other half, native code, is linked into the page's runtime, and only the page's own copy finds it.
IN_THE_PAGE = ["AddIns/Misc/Terminal/LibGhostty.Net.dll"]


def existing(path, hint):
    if not os.path.exists(path):
        sys.exit(f"{path} is missing: {hint}")
    return path


def assemblies_of_page():
    """The names of the assemblies in the page's runtime, which asks for a file of the IDE only when it has none itself."""
    framework = existing(os.path.join(BROWSER, "Page/out/wwwroot/_framework"), "dotnet publish Page/Page.csproj -c Release -o Page/out")
    found = (re.fullmatch(r"(.+?)(\.[a-z0-9]{10})?\.wasm", name) for name in os.listdir(framework))
    return {match[1].lower() + ".dll" for match in found if match}


def stage_design_host(source, output, in_page):
    """The design host has the page's runtime for itself, in a worker, and there it finds only what is in its folder."""
    os.makedirs(output)
    host = existing(os.path.join(source, "WpfDesign.SurfaceHost.dll"), "is the WPF designer built?")
    for name in os.listdir(os.path.dirname(host)):
        # ProGPU.* and PrintingTools.* are leftovers of an older OpenAvalon in a folder that was built more than once.
        if name.endswith(".dll") and name.lower() not in in_page and not name.startswith(("ProGPU.", "PrintingTools.")):
            shutil.copy2(os.path.join(source, name), output)
    shutil.copy2(existing(os.path.join(BROWSER, "DesignHost/bin/Release/net11.0", DESIGN_HOST), "dotnet build DesignHost/DesignHost.csproj -c Release"), output)


def main(output, source, configuration):
    services = existing(os.path.join(BROWSER, "Services/bin/Release/net11.0", SERVICES), "dotnet build Services/Services.csproj -c Release")
    patcher = existing(os.path.join(BROWSER, "Patcher/bin/Release/net11.0/Patcher.dll"), "dotnet build Patcher/Patcher.csproj -c Release")
    in_page = assemblies_of_page()
    ide = os.path.join(REPOSITORY, "artifacts/browser/ide")
    stage_ide.stage(source, ide, configuration, without=LEFT_OUT)
    hide_entries.main(ide)
    stage_design_host(os.path.join(source, HOST), os.path.join(ide, HOST), in_page)
    # Before the Patcher, which would keep the desktop's precompiled code of what it changes.
    print(il_only.strip_folder(ide), "assemblies made IL only", flush=True)
    shutil.copy2(services, ide)
    shutil.copytree(os.path.join(BROWSER, "Samples"), os.path.join(ide, "samples"), ignore=shutil.ignore_patterns("bin", "obj"))
    for arguments in (["ide", ide, services, "blocking-calls.txt"], ["methods", ide, "shared-changes.txt"]):
        arguments[-1] = os.path.join(BROWSER, "Patcher", arguments[-1])
        if subprocess.run([os.environ.get("DOTNET", "dotnet"), patcher, *arguments]).returncode != 0:
            sys.exit("The IDE's assemblies were not changed.")
    # After the Patcher, which follows references to them.
    for name in os.listdir(ide):
        if name.lower() in in_page:
            os.remove(os.path.join(ide, name))
    for path in IN_THE_PAGE:
        os.remove(existing(os.path.join(ide, path), "is the Terminal add-in built?"))
    size, saved = archive.pack(ide, output)
    print(f"{output}: {size >> 20} MB, and {saved >> 20} MB as links")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("output")
    parser.add_argument("--ide-source", default=REPOSITORY)
    parser.add_argument("--configuration", default="Debug")
    arguments = parser.parse_args()
    main(os.path.abspath(arguments.output), os.path.abspath(arguments.ide_source), arguments.configuration)
