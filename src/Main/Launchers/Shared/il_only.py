"""Makes ReadyToRun assemblies plain IL ones, in place. Their precompiled code is for the desktop, and a runtime for another system refuses
such a file.

    il_only.py <folder>
"""
import os
import struct
import sys

RESOURCES, DEBUG, CLI_HEADER = 2, 6, 14


def strip(image):
    """Removes the precompiled code's traces from the bytearray of a file. False: there were none, or it is no assembly."""
    if image[:2] != b"MZ":
        return False
    pe, = struct.unpack_from("<I", image, 0x3C)
    sections, = struct.unpack_from("<H", image, pe + 6)
    optional_size, = struct.unpack_from("<H", image, pe + 20)
    optional = pe + 24
    is_64_bit = struct.unpack_from("<H", image, optional)[0] == 0x20B
    directories = optional + (112 if is_64_bit else 96)
    address, = struct.unpack_from("<I", image, directories + CLI_HEADER * 8)
    if address == 0:
        return False
    for i in range(sections):
        start, size, offset = struct.unpack_from("<III", image, optional + optional_size + i * 40 + 12)
        if start <= address < start + size:
            header = address - start + offset
            break
    else:
        return False
    if struct.unpack_from("<I", image, header + 64)[0] == 0:
        return False
    flags, = struct.unpack_from("<I", image, header + 16)
    struct.pack_into("<I", image, header + 16, flags & ~4 | 1)  # not IL_LIBRARY, but ILONLY
    struct.pack_into("<II", image, header + 64, 0, 0)  # the managed native header
    for i in range(16):
        if i not in (RESOURCES, DEBUG, CLI_HEADER):
            struct.pack_into("<II", image, directories + i * 8, 0, 0)
    struct.pack_into("<H", image, pe + 4, 0xAA64 if is_64_bit else 0x14C)
    return True


def strip_folder(folder):
    count = 0
    for root, _, files in os.walk(folder):
        for name in files:
            if name.lower().endswith(".dll"):
                path = os.path.join(root, name)
                with open(path, "rb") as file:
                    image = bytearray(file.read())
                if strip(image):
                    with open(path, "wb") as file:
                        file.write(image)
                    count += 1
    return count


if __name__ == "__main__":
    print(strip_folder(sys.argv[1]), "assemblies made IL only")
