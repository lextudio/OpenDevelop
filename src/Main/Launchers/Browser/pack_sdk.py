"""Makes sdk.tar for the page: the managed part of the .NET SDK, with compilers that need no process, changed by the Patcher. Beside it comes
sdk-outline.tar, which stands for it until a project opens.

    pack_sdk.py <sdk.tar>

It packs the SDK that `dotnet --version` names in the repository's folder. DOTNET is the program, if it is not `dotnet`. Needs the Patcher,
built for Release.
"""
import fnmatch
import os
import re
import shutil
import subprocess
import sys

BROWSER = os.path.dirname(os.path.abspath(__file__))
LAUNCHERS = os.path.dirname(BROWSER)
REPOSITORY = os.path.dirname(os.path.dirname(os.path.dirname(LAUNCHERS)))
DOTNET = os.environ.get("DOTNET", "dotnet")
sys.dont_write_bytecode = True
sys.path.insert(1, os.path.join(LAUNCHERS, "Shared"))
import archive  # noqa: E402
import il_only  # noqa: E402

# What a build in one process never uses: files by name, and paths below the SDK's folder.
SKIPPED_NAMES = ("net4*", "*.resources.dll", "*.pdb", "*.dylib", "*.so", "*.exe")
SKIPPED_PATHS = ("DotnetTools", "Containers", "TestHost*", "runtimes", "Sdks/Microsoft.NET.Sdk.Razor", "Sdks/*WebAssembly*",
                 "Sdks/*StaticWebAssets*", "SdkResolvers/*Workload*")


def matches(name, patterns):
    return any(fnmatch.fnmatchcase(name, pattern) for pattern in patterns)


def installed_sdk():
    """The folder of the SDK that the repository uses."""
    def ask(option):
        return subprocess.run([DOTNET, option], cwd=REPOSITORY, check=True, capture_output=True, text=True).stdout
    version = ask("--version").strip()
    for line in ask("--list-sdks").splitlines():
        if line.startswith(version + " ["):
            return os.path.join(line[line.index("[") + 1:line.rindex("]")], version)
    sys.exit(f"{DOTNET} does not list its SDK {version}")


def build(project):
    """Builds a task for the SDK, against the same SDK, and gives its assembly."""
    subprocess.run([DOTNET, "build", project, "-c", "Release", "-v:q", "-nologo", "-clp:NoSummary"], cwd=REPOSITORY, check=True)
    return os.path.join(project, "bin/Release/net11.0", os.path.basename(project) + ".dll")


def copy_sdk(source, target):
    def ignore(folder, names):
        below = os.path.relpath(folder, source)
        return [name for name in names if matches(name, SKIPPED_NAMES) or matches(os.path.normpath(os.path.join(below, name)), SKIPPED_PATHS)]
    shutil.copytree(source, target, ignore=ignore)


def pack_outline(dotnet, runtime, version, output):
    """The names that the IDE asks for when it starts, as empty files, and the templates of new projects and files."""
    outline = os.path.join(REPOSITORY, "artifacts/browser/sdk-outline")
    archive.clear(outline)
    for name in ("dotnet", f"shared/Microsoft.NETCore.App/{runtime}/.version", f"sdk/{version}/Microsoft.Build.NuGetSdkResolver.dll"):
        if not os.path.exists(os.path.join(dotnet, name)):
            sys.exit(f"The SDK has no {name}")
        os.makedirs(os.path.dirname(os.path.join(outline, name)), exist_ok=True)
        open(os.path.join(outline, name), "w").close()
    # File > New reads these, before a project needs the SDK.
    shutil.copytree(os.path.join(dotnet, "templates"), os.path.join(outline, "templates"))
    archive.pack(outline, output)


def main(output):
    patcher = os.path.join(BROWSER, "Patcher/bin/Release/net11.0/Patcher.dll")
    if not os.path.exists(patcher):
        sys.exit(f"{patcher} is missing: dotnet build Patcher/Patcher.csproj -c Release")
    source = installed_sdk()
    dotnet = os.path.join(REPOSITORY, "artifacts/browser/sdk")
    archive.clear(dotnet)

    sdk = os.path.join(dotnet, "sdk", os.path.basename(source))
    copy_sdk(source, sdk)
    shutil.copy2(build(os.path.join(LAUNCHERS, "Shared/InProcessCsc")), os.path.join(sdk, "Roslyn"))
    shutil.copy2(build(os.path.join(BROWSER, "Sdk/InProcessFsc")), os.path.join(sdk, "FSharp"))
    imports = os.path.join(sdk, "Current/Imports/Microsoft.Common.props/ImportBefore")
    os.makedirs(imports, exist_ok=True)
    shutil.copy2(os.path.join(BROWSER, "Sdk/Browser.props"), imports)

    with open(os.path.join(sdk, "Microsoft.NETCoreSdk.BundledVersions.props"), encoding="utf-8") as file:
        runtime = re.search(r"<BundledNETCoreAppPackageVersion>(.+?)<", file.read())[1]
    references = os.path.join("packs/Microsoft.NETCore.App.Ref", runtime)
    shutil.copytree(os.path.join(os.path.dirname(os.path.dirname(source)), references), os.path.join(dotnet, references),
                    ignore=lambda folder, names: [name for name in names if name.endswith(".xml") and name != "FrameworkList.xml"])
    # The IDE takes a folder for an SDK's when it has these. They are never run.
    os.makedirs(os.path.join(dotnet, "shared/Microsoft.NETCore.App", runtime))
    open(os.path.join(dotnet, "shared/Microsoft.NETCore.App", runtime, ".version"), "w").close()
    # The templates of console programs, libraries and tests. Those for the web and for Windows make projects that a page cannot build or run.
    templates = os.path.join("templates", runtime)
    shutil.copytree(os.path.join(os.path.dirname(os.path.dirname(source)), templates), os.path.join(dotnet, templates),
                    ignore=lambda folder, names: [name for name in names if not name.lower().startswith("microsoft.dotnet.common.")])
    if len(os.listdir(os.path.join(dotnet, templates))) < 2:
        sys.exit("The SDK has not both packages microsoft.dotnet.common.*templates")
    with open(os.path.join(dotnet, "dotnet"), "w", encoding="utf-8") as file:
        file.write("#!/bin/sh\n")

    # Before the Patcher, which would keep the desktop's precompiled code of what it changes.
    print(il_only.strip_folder(dotnet), "assemblies made IL only", flush=True)
    lists = [os.path.join(BROWSER, "Patcher", name) for name in ("sdk-changes.txt", "shared-changes.txt")]
    if subprocess.run([DOTNET, patcher, "methods", sdk, *lists]).returncode != 0:
        sys.exit("The SDK's assemblies were not changed.")
    pack_outline(dotnet, runtime, os.path.basename(source), os.path.join(os.path.dirname(output), "sdk-outline.tar"))
    size, saved = archive.pack(dotnet, output)
    print(f"{output}: {size >> 20} MB, and {saved >> 20} MB as links")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(os.path.abspath(sys.argv[1]))
