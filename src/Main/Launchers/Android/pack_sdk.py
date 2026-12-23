"""Packs the managed part of the .NET SDK for a tablet: the layout of a dotnet folder, and packages/ with what a WPF project needs.

    pack_sdk.py <output folder> <dotnet folder> <SDK version> <InProcessCsc.dll> <project.assets.json of Sdk/WpfPackages.csproj> <OpenAvalon.Sdk version>
"""
import fnmatch
import json
import os
import shutil
import sys

LAUNCHERS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(LAUNCHERS, "Shared"))
import il_only  # noqa: E402

# What a build in one process never uses: files by name, and paths below the SDK's folder.
SKIPPED_NAMES = ("net472", "*.resources.dll", "*.dylib", "*.so", "*.exe")
SKIPPED_PATHS = ("FSharp", "DotnetTools", "Containers", "TestHost*", "Sdks/Microsoft.NET.Sdk.Razor", "Sdks/*WebAssembly*",
                 "Sdks/*StaticWebAssets*", "SdkResolvers/*Workload*")


def matches(name, patterns):
    return any(fnmatch.fnmatchcase(name, pattern) for pattern in patterns)


def copy_sdk(source, target):
    def ignore(folder, names):
        below = os.path.relpath(folder, source)
        return [name for name in names if matches(name, SKIPPED_NAMES) or matches(os.path.normpath(os.path.join(below, name)), SKIPPED_PATHS)]
    shutil.copytree(source, target, ignore=ignore)


def copy_package(source, target):
    # Nothing that was built runs on the tablet, so the native libraries can stay behind.
    shutil.copytree(source, target, ignore=shutil.ignore_patterns("*.nupkg", "*.snupkg", "native"))


def main(output, dotnet, version, compiler, assets, openavalon_sdk):
    marker = os.path.join(output, ".packed")
    if os.path.isdir(output) and os.listdir(output) and not os.path.exists(marker):
        sys.exit(f"{output} is not a folder of this script; it is not replaced.")
    shutil.rmtree(output, ignore_errors=True)
    os.makedirs(output)
    open(marker, "w").close()

    sdk = os.path.join(output, "sdk", version)
    copy_sdk(os.path.join(dotnet, "sdk", version), sdk)
    shutil.copy2(compiler, os.path.join(sdk, "Roslyn"))
    additions = os.path.join(LAUNCHERS, "Android", "Sdk")
    for name, folder in (("Android.props", "Imports/Microsoft.Common.props"), ("Android.targets", "Microsoft.Common.targets")):
        target = os.path.join(sdk, "Current", folder, "ImportBefore")
        os.makedirs(target, exist_ok=True)
        shutil.copy2(os.path.join(additions, name), target)
    references = os.path.join(dotnet, "packs", "Microsoft.NETCore.App.Ref")
    newest = max(os.listdir(references), key=lambda name: [int(part) for part in name.split("-")[0].split(".")])
    shutil.copytree(os.path.join(references, newest), os.path.join(output, "packs", "Microsoft.NETCore.App.Ref", newest),
                    ignore=lambda folder, names: [name for name in names if name.endswith(".xml") and "/ref/" in folder.replace(os.sep, "/") + "/"])

    # The templates of console programs, libraries and tests; those for the web and for Windows need what is not packed.
    common = f"microsoft.dotnet.common.itemtemplates.{version}.nupkg"
    templates = next((folder for folder, _, files in os.walk(os.path.join(dotnet, "templates")) if common in files), None)
    if templates is None:
        sys.exit(f"{dotnet} has no templates of the SDK {version}")
    target = os.path.join(output, "templates", os.path.basename(templates))
    os.makedirs(target)
    for name in fnmatch.filter(os.listdir(templates), "microsoft.dotnet.common.*.nupkg"):
        shutil.copy2(os.path.join(templates, name), target)

    with open(assets, encoding="utf-8") as file:
        restored = json.load(file)
    folders = list(restored["packageFolders"])
    packages = [library["path"] for library in restored["libraries"].values() if library["type"] == "package"]
    # Reference packs that the SDK downloads: "[11.0.1, 11.0.1]" is their version.
    for framework in restored["project"]["frameworks"].values():
        packages += [f"{pack['name'].lower()}/{pack['version'].strip('[]').split(',')[0]}" for pack in framework.get("downloadDependencies", [])]
    for package in ["openavalon.sdk/" + openavalon_sdk.lower(), *packages]:
        source = next((path for path in (os.path.join(folder, package) for folder in folders) if os.path.isdir(path)), None)
        if source is None:
            sys.exit(f"The package {package} is not in {', '.join(folders)}")
        copy_package(source, os.path.join(output, "packages", package))
    print(len(packages) + 1, "packages,", il_only.strip_folder(output), "assemblies made IL only in", output)


if __name__ == "__main__":
    if len(sys.argv) != 7:
        sys.exit(__doc__)
    main(*sys.argv[1:])
