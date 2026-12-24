"""Builds the whole site into Page/out/wwwroot, after the desktop build (./build.ps1). DOTNET is the program, if it is not `dotnet`.

    build_site.py [--aot] [--configuration Release] [--ide-source <another checkout whose desktop build is used>]

--aot compiles the page and the C# worker ahead of time: slow to build (many minutes, several GB of memory), fast to use.
--configuration names the desktop build whose files are taken, Debug if it is not given. Only a Debug build has the actions that Tests needs.
"""
import argparse
import os
import shutil
import subprocess
import sys

BROWSER = os.path.dirname(os.path.abspath(__file__))
DOTNET = os.environ.get("DOTNET", "dotnet")
SITE = os.path.join(BROWSER, "Page/out/wwwroot")


def run(*command):
    print("> " + " ".join(command), flush=True)
    if subprocess.run(command, cwd=BROWSER).returncode != 0:
        sys.exit("Failed: " + " ".join(command))


def dotnet(command, project, *options):
    run(DOTNET, command, project, "-c", "Release", "-v:q", "--nologo", "-clp:NoSummary;ErrorsOnly", *options)


def main(aot, configuration, source):
    ide = "-p:IdeConfiguration=" + configuration
    compiled = ["-p:RunAOTCompilation=true"] if aot else []
    for name in ("Console", "FileVersion", "Process", "Watcher"):
        dotnet("build", "Runtime/" + name)
    # Files of an earlier publish would stay. A page mixed with those of another OpenAvalon, or of the other way to compile, does not start.
    for name in ("Page", "CSharp", "Build"):
        for folder in ("obj", "out"):
            shutil.rmtree(os.path.join(BROWSER, name, folder), ignore_errors=True)
    dotnet("publish", "Page/Page.csproj", "-f", "net11.0-browser", "-o", "Page/out", *compiled)
    dotnet("publish", "CSharp/CSharpWorker.csproj", "-o", "CSharp/out", ide, *compiled)
    dotnet("publish", "Build/BuildWorker.csproj", "-o", "Build/out")
    for name in ("CSharp", "Build"):
        shutil.copytree(os.path.join(BROWSER, name, "out/wwwroot"), os.path.join(SITE, name.lower()))
    dotnet("build", "Services/Services.csproj", ide)
    dotnet("build", "DesignHost/DesignHost.csproj")
    dotnet("build", "Patcher/Patcher.csproj")
    run(sys.executable, "pack_ide.py", os.path.join(SITE, "ide.tar"), "--configuration", configuration, *(["--ide-source", source] if source else []))
    run(sys.executable, "pack_sdk.py", os.path.join(SITE, "sdk.tar"))
    run(sys.executable, "pack_licenses.py", SITE, *(["--ide-source", source] if source else []))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--aot", action="store_true")
    parser.add_argument("--configuration", default="Debug", choices=("Debug", "Release"))
    parser.add_argument("--ide-source")
    arguments = parser.parse_args()
    main(arguments.aot, arguments.configuration, arguments.ide_source and os.path.abspath(arguments.ide_source))
