#!/usr/bin/env python3
"""Takes the entries of hidden-entries.txt out of the manifests (.addin) below a folder:

    hide_entries.py <folder with AddIns>
"""
import json
import os
import sys
import xml.etree.ElementTree as ElementTree

LIST = os.path.join(os.path.dirname(os.path.abspath(__file__)), "hidden-entries.txt")


def entries(file=LIST):
    with open(file, encoding="utf-8") as lines:
        return {tuple(line.split()) for line in lines if line.strip() and not line.startswith("#")}


def hide(folder, wanted):
    """Returns the entries that no manifest has."""
    missing = set(wanted)

    def clean_settings(page, path):
        """The IDE draws a page of settings from the list in this attribute."""
        settings = json.loads(page.get("extensionSettings", "[]"))
        hidden = {(path, setting["Id"]) for setting in settings} & wanted
        if hidden:
            page.set("extensionSettings", json.dumps([s for s in settings if (path, s["Id"]) not in hidden], ensure_ascii=False))
            missing.difference_update(hidden)
        return bool(hidden)

    def clean(parent, path):
        changed = False
        for element in list(parent):
            key = (path, element.get("id"))
            if key in wanted:
                parent.remove(element)
                missing.discard(key)
                changed = True
            else:
                # A condition has no id and adds nothing to the path of what it holds.
                inner = f"{path}/{element.get('id')}" if element.get("id") else path
                changed |= clean_settings(element, inner)
                changed |= clean(element, inner)
        return changed

    for root, _, files in os.walk(folder):
        for name in files:
            if not name.endswith(".addin"):
                continue
            file = os.path.join(root, name)
            manifest = ElementTree.parse(file)
            # The IDE takes the only attribute of a Path, whatever its name.
            if any([clean(path, next(iter(path.attrib.values())).rstrip("/")) for path in manifest.getroot().findall("Path")]):
                manifest.write(file, encoding="utf-8", xml_declaration=True)
    return missing


def main(folder):
    wanted = entries()
    missing = hide(folder, wanted)
    if missing:
        sys.exit("No manifest has these entries of hidden-entries.txt: " + ", ".join(" ".join(key) for key in sorted(missing)))
    print(len(wanted), "entries hidden that a page cannot serve", flush=True)


if __name__ == "__main__":
    main(sys.argv[1])
