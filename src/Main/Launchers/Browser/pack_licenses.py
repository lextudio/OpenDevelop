"""Makes licenses/ in the site: the licenses and notices of everything that the site sends, with an index.html that lists them.

    pack_licenses.py <site> [--ide-source <another checkout whose desktop build is used>]

It starts from the files of the site: the source of each assembly and font has to be known, and so has its license. Otherwise it names what
is missing and fails, and the site must not be published. Needs the whole site, the obj folders of the build that made it, and pwsh.
"""
import argparse
import collections
import html
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile

import pack_sdk

BROWSER, REPOSITORY, DOTNET = pack_sdk.BROWSER, pack_sdk.REPOSITORY, pack_sdk.DOTNET
LEGAL = os.path.join(REPOSITORY, "legal")
OUTPUT = "licenses"
PAGE_PROJECTS = ("Page", "CSharp", "Build")
REQUIRED_LIBRARIES = "src/AddIns/Misc/PackageManagement/RequiredLibraries"
PATCH_LISTS = "https://github.com/lextudio/OpenDevelop/tree/master/src/Main/Launchers/Browser/Patcher"

# Texts for packages that name a license but do not contain it.
STANDARD_TEXTS = {"MIT": "MIT.txt", "Apache-2.0": "Apache-2.0.txt", "BSD-2-Clause": "BSD-2-Clause.txt", "Zlib": "Zlib.txt"}
# Packages without a license in their metadata; the answer comes from the project's own page.
KNOWN_LICENSES = {
    "K4os.Compression.LZ4": "MIT",
    "LeXtudio.DevFlow.Agent.Core": "MIT",
    "LeXtudio.DevFlow.Agent.Wpf.OpenAvalon": "MIT",
    "StbImageSharp": "Public domain",
    "StbImageWriteSharp": "Public domain",
}
# By the start of the file's name. A text is a path in the repository, or in a package that the page uses.
FONTS = {
    "LibreWPF.FluentSymbols": ["legal/LibreWPF.FluentSymbols/" + name for name in
                               ("NOTICE.md", "FluentSystemIcons-MIT.txt", "Uno.Fonts-APACHE-2.0.txt", "WPF-Samples-MIT.txt")],
    "MapleMono-CN": ["data/fonts/MapleMonoCN/" + name for name in ("LICENSE.txt", "ResourceHanRounded-LICENSE.md", "SourceHanSans-LICENSE.txt")],
    "OpenMono-": ["data/fonts/OpenMono/OFL.txt"],
    "Roboto-": ["Uno.Fonts.Roboto:OFL.txt"],
}
NOTICE_FILE = re.compile(r"(licen[cs]e|copying|copyright|(third-?party-?)?notices?|ofl)([._-].*)?$", re.IGNORECASE)

problems = []


def problem(text):
    problems.append(text)


class Folder:
    """licenses/, with the entries of index.html."""

    def __init__(self, path):
        self.path = path
        self.sections = []
        shutil.rmtree(path, ignore_errors=True)
        os.makedirs(path)

    def add(self, source, target):
        """Copies a text under a name that a browser shows and does not download. Gives its address, or None when there is no such file."""
        if not os.path.isfile(source):
            problem(f"{source} is missing")
            return None
        stem, extension = os.path.splitext(target)
        target = stem + extension.lower() if extension.lower() in (".txt", ".json") else target + ".txt"
        path = os.path.join(self.path, target)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        shutil.copyfile(source, path)
        return target.replace(os.sep, "/")

    def add_all(self, source, target):
        """Copies the license and notice files of a folder."""
        found = [os.path.relpath(os.path.join(root, name), source) for root, _, names in os.walk(source) for name in names
                 if NOTICE_FILE.match(name) or "notices" in os.path.relpath(root, source).lower().split(os.sep)]
        return [self.add(os.path.join(source, name), os.path.join(target, name)) for name in sorted(found)]

    def section(self, title, text, links):
        self.sections.append((title, text, [link for link in links if link]))

    def write_index(self, packages):
        def link(address):
            return f'<a href="{html.escape(address)}">{html.escape(address)}</a>'
        lines = ["<!DOCTYPE html>", '<html lang="en">', '<meta charset="utf-8">', "<title>OpenDevelop in the browser: licenses</title>",
                 "<style>body { font: 15px/1.5 sans-serif; max-width: 60em; margin: 2em auto; padding: 0 1em } "
                 "td { vertical-align: top; padding: .2em 1em .2em 0; overflow-wrap: anywhere }</style>",
                 "<h1>Licenses</h1>", "<p>What OpenDevelop in the browser consists of, and the licenses and notices of each part.</p>"]
        for title, text, links in self.sections:
            lines += [f"<h2>{html.escape(title)}</h2>", f"<p>{text}</p>", "<ul>", *(f"<li>{link(address)}</li>" for address in links), "</ul>"]
        lines += ["<h2>NuGet packages</h2>", f"<p>Also as an SPDX list: {link('packages.spdx.json')}</p>", "<table>",
                  "<tr><th>Package<th>License<th>Copyright or authors<th>Texts</tr>"]
        for name, terms, owner, links in packages:
            lines.append(f"<tr><td>{html.escape(name)}<td>{html.escape(terms)}<td>{html.escape(owner)}<td>{'<br>'.join(map(link, links))}</tr>")
        lines += ["</table>", "</html>", ""]
        with open(os.path.join(self.path, "index.html"), "w", encoding="utf-8", newline="\n") as file:
            file.write("\n".join(lines))


def files_of_site(site):
    """The names of the assemblies in the runtimes, of those in the IDE's folder, and of the fonts. The SDK has notices of its own."""
    in_runtimes, names = set(), set()
    for root, _, files in os.walk(site):
        for name in files:
            # A runtime's assembly: Name.<fingerprint>.wasm. dotnet.native.wasm is the runtime itself.
            if name.endswith(".wasm") and not name.startswith("dotnet.native."):
                in_runtimes.add(re.sub(r"(\.[a-z0-9]{10})?\.wasm$", ".dll", name))
            else:
                names.add(name)
    with tarfile.open(os.path.join(site, "ide.tar")) as archive:
        names |= {os.path.basename(entry.name) for entry in archive if not entry.isdir()}
    assemblies = {name.replace(".resources.dll", ".dll") for name in names if name.endswith(".dll")}
    return in_runtimes, assemblies, {name for name in names if name.lower().endswith((".ttf", ".otf", ".woff", ".woff2"))}


def find_files(folder, wanted, skipped=()):
    """The files with a wanted name below a folder, not in build output."""
    for root, folders, files in os.walk(folder):
        folders[:] = [name for name in folders if name not in ("bin", "node_modules", ".git") and os.path.join(root, name) not in skipped]
        for name in files:
            if wanted(name):
                yield os.path.join(root, name)


def assemblies_of_projects(source):
    """The assemblies built from source, with the folder of the submodule, or None for OpenDevelop's own."""
    projects = {}
    for top in ("externals", "src"):
        for path in find_files(os.path.join(source, top), lambda name: name.endswith((".csproj", ".vbproj", ".fsproj"))):
            submodule = "/".join(os.path.relpath(path, source).split(os.sep)[:2]) if top == "externals" else None
            with open(path, encoding="utf-8-sig") as file:
                names = re.findall(r"<AssemblyName[^>]*>([^<$]+)<", file.read())
            for name in [*names, os.path.splitext(os.path.basename(path))[0]]:
                projects[name.lower() + ".dll"] = submodule
    return projects


class Packages:
    """The packages that NuGet restored for the desktop build and for the page."""

    def __init__(self, source, page_objects):
        self.by_assembly = collections.defaultdict(set)
        self.of_page = set()
        launchers = os.path.join(source, "src/Main/Launchers")
        graphs = list(find_files(os.path.join(source, "src"), lambda name: name == "project.assets.json", {launchers}))
        for name in PAGE_PROJECTS:
            graph = os.path.join(page_objects(name), "project.assets.json")
            if os.path.exists(graph):
                self.read(graph, is_page=True)
            else:
                problem(f"{graph} is missing: build the site first")
        for graph in graphs:
            self.read(graph)

    def read(self, graph, is_page=False):
        with open(graph, encoding="utf-8") as file:
            assets = json.load(file)
        for package, library in assets.get("libraries", {}).items():
            if library["type"] != "package":
                continue
            if is_page:  # They also bring native code, which is linked into the runtime, and scripts.
                self.of_page.add(package)
            for path in library["files"]:
                # Not the programs that some packages contain with copies of their dependencies.
                if path.endswith(".dll") and path.startswith(("lib/", "runtimes/", "analyzers/", "contentFiles/")):
                    self.by_assembly[os.path.basename(path).lower()].add(package)


def packages_folder():
    text = subprocess.run([DOTNET, "nuget", "locals", "global-packages", "--list"], cwd=REPOSITORY, check=True, capture_output=True, text=True).stdout
    return text.split("global-packages:", 1)[1].strip()


def folder_of(root, package):
    return os.path.join(root, *package.lower().split("/"))


def describe(root, packages, output):
    """Lets the script of the desktop's payload collect the licenses. Gives its list of packages."""
    with tempfile.TemporaryDirectory() as folder:
        graph = os.path.join(folder, "project.assets.json")
        with open(graph, "w", encoding="utf-8") as file:
            json.dump({"targets": {"site": {package: {"type": "package"} for package in sorted(packages)}}}, file)
        manifest = os.path.join(output, "packages.spdx.json")
        subprocess.run(["pwsh", "-NoProfile", "-File", os.path.join(REPOSITORY, "build/export-spdx-sbom.ps1"), "-AssetsFile", graph,
                        "-PackageRoot", root, "-OutputPath", manifest], check=True)
    with open(manifest, encoding="utf-8-sig") as file:
        return json.load(file)["packages"]


def owner_of(folder):
    name = next(name for name in os.listdir(folder) if name.endswith(".nuspec"))
    with open(os.path.join(folder, name), encoding="utf-8-sig") as file:
        text = file.read()
    found = re.search(r"<copyright>(.+?)</copyright>", text, re.DOTALL) or re.search(r"<authors>(.+?)</authors>", text, re.DOTALL)
    return html.unescape(found[1].strip()) if found else ""


def add_packages(folder, root, packages):
    rows, standard = [], set()
    for entry in describe(root, packages, folder.path):
        name, version, terms = entry["name"], entry["versionInfo"], entry["licenseDeclared"]
        package = f"{name}/{version}"
        source = folder_of(root, package)
        links = folder.add_all(source, os.path.join("packages", name, version))
        if terms == "NOASSERTION":
            terms = KNOWN_LICENSES.get(name)
            if terms is None:
                problem(f"{package} names no license: look for it and add it to KNOWN_LICENSES")
                continue
        elif terms.startswith("LicenseRef-"):
            terms = "See the text"
        if terms in STANDARD_TEXTS:
            standard.add(terms)
        elif terms != "Public domain" and not links and name not in font_packages():
            problem(f"{package} ({terms}) contains no text of its license")
        rows.append((f"{name} {version}", terms, owner_of(source), links))
    folder.section("Standard texts", "Of the licenses that the packages below name.",
                   [folder.add(os.path.join(LEGAL, STANDARD_TEXTS[terms]), os.path.join("texts", STANDARD_TEXTS[terms])) for terms in sorted(standard)])
    return rows


def font_packages():
    """Their fonts are listed with their texts under Fonts."""
    return ("LeXtudio.Fonts.OpenMono", "LeXtudio.Fonts.MapleMonoCN")


def add_fonts(folder, fonts, root, packages):
    links = []
    for font in sorted(fonts):
        texts = next((texts for start, texts in FONTS.items() if font.startswith(start)), None)
        if texts is None:
            problem(f"The font {font} is not in FONTS")
            continue
        for text in texts:
            package, _, name = text.rpartition(":")
            if package:
                found = [entry for entry in packages if entry.split("/")[0] == package]
                source = os.path.join(folder_of(root, found[0]), name) if found else f"the package {package}"
            else:
                source, package = os.path.join(REPOSITORY, text), os.path.basename(os.path.dirname(text))
            link = folder.add(source, os.path.join("fonts", package, os.path.basename(name)))
            if link not in links:
                links.append(link)
    folder.section("Fonts", ", ".join(map(html.escape, sorted(fonts))), links)


def add_dotnet(folder):
    sdk = pack_sdk.installed_sdk()
    dotnet = os.path.dirname(os.path.dirname(sdk))
    folder.section(".NET SDK", "With MSBuild, NuGet and the C#, Visual Basic and F# compilers. Some assemblies of the .NET SDK and NuGet were changed so "
                   f'that they run in a browser; <a href="{PATCH_LISTS}">the lists of the changes</a> name every method.',
                   [folder.add(os.path.join(dotnet, name), os.path.join("dotnet-sdk", name)) for name in ("LICENSE.txt", "ThirdPartyNotices.txt")])

    with open(os.path.join(sdk, "Microsoft.NETCoreSdk.BundledVersions.props"), encoding="utf-8") as file:
        version = re.search(r"<BundledNETCoreAppPackageVersion>(.+?)<", file.read())[1]
    runtime = os.path.join(dotnet, "packs/Microsoft.NETCore.App.Runtime.Mono.browser-wasm", version)
    folder.section(".NET runtime for the browser", "In the page and in its workers.",
                   [folder.add(os.path.join(runtime, name), os.path.join("dotnet-runtime", name)) for name in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")])

    packs = os.path.join(dotnet, "packs")
    tools = [os.path.join(packs, name, version, "tools/emscripten") for name in sorted(os.listdir(packs))
             if re.fullmatch(r"Microsoft\.NET\.Runtime\.Emscripten\..+\.Sdk\..+", name)]
    tools = [path for path in tools if os.path.isdir(path)]
    if len(tools) != 1:
        problem(f"{packs} has {len(tools)} versions of Emscripten for .NET {version}, not one")
    else:
        libraries = ("libc/musl/COPYRIGHT", "compiler-rt/LICENSE.TXT", "libcxx/LICENSE.TXT", "libcxxabi/LICENSE.TXT", "libunwind/LICENSE.TXT")
        folder.section("Emscripten", "Its C and C++ libraries are part of the runtime.",
                       [folder.add(os.path.join(tools[0], "LICENSE"), "emscripten/LICENSE"),
                        *(folder.add(os.path.join(tools[0], "system/lib", name), os.path.join("emscripten", name)) for name in libraries)])
    # Every assembly of the framework is in the runtime's folder.
    return {name.lower() for _, _, names in os.walk(runtime) for name in names if name.endswith(".dll")}


def main(site, source, page_objects=lambda name: os.path.join(BROWSER, name, "obj")):
    root = packages_folder()
    in_runtimes, assemblies, fonts = files_of_site(site)
    restored = Packages(source, page_objects)
    projects = assemblies_of_projects(source)
    folder = Folder(os.path.join(site, OUTPUT))

    folder.section("OpenDevelop", "The IDE, the page and the parts that both contain as source.",
                   [folder.add(os.path.join(REPOSITORY, name), name) for name in ("LICENSE", "THIRD-PARTY-NOTICES.md")]
                   + [folder.add(os.path.join(LEGAL, "Apache-2.0.txt"), "sources/MonoDevelop.AspNetCore-Apache-2.0.txt")])
    framework = add_dotnet(folder)
    add_fonts(folder, fonts, root, restored.of_page)

    packages, submodules, libraries = set(restored.of_page), set(), set()
    bundled = {name.lower() for name in os.listdir(os.path.join(source, REQUIRED_LIBRARIES))}
    # Some old packages have assemblies with the names of the framework's own, which are the ones in a runtime.
    for assembly in sorted(assemblies | {name for name in in_runtimes if name.lower() not in framework}):
        name = assembly.lower()
        found = {package for package in restored.by_assembly.get(name, ()) if os.path.isdir(folder_of(root, package))}
        if found:
            packages |= found
        elif name in projects:
            submodules.add(projects[name])
        elif name in bundled:
            libraries.add(assembly)
        elif name not in framework:
            problem(f"{assembly} comes from no known package or project. Is it left over from an earlier build?")
    for submodule in sorted(submodules - {None}):
        folder.section(submodule.split("/")[1], "Built from source.", [folder.add(os.path.join(source, submodule, "LICENSE"), os.path.join("sources", submodule, "LICENSE"))])
    if libraries:
        folder.section(", ".join(sorted(libraries)), "Libraries of the package manager.",
                       [folder.add(os.path.join(source, REQUIRED_LIBRARIES, name), os.path.join("sources/NuGet", name)) for name in ("COPYRIGHT.txt", "LICENSE.txt")])

    missing = sorted(package for package in packages if not os.path.isdir(folder_of(root, package)))
    for package in missing:
        problem(f"{package} is not in {root}")
    folder.write_index(add_packages(folder, root, packages - set(missing)))
    if problems:
        shutil.rmtree(folder.path)  # Never a list that looks complete.
        sys.exit("The licenses of the site are not complete:\n  " + "\n  ".join(problems))
    print(f"{folder.path}: {len(packages)} packages, {sum(len(files) for _, _, files in os.walk(folder.path))} files")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("site")
    parser.add_argument("--ide-source", default=REPOSITORY)
    arguments = parser.parse_args()
    main(os.path.abspath(arguments.site), os.path.abspath(arguments.ide_source))
