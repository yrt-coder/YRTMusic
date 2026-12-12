import argparse
import hashlib
import json
from pathlib import Path
import re
import zipfile
import zlib


BRANCH = re.compile(rb"[\xe8\xe9]...", re.DOTALL)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def map_branch_offsets(block, position):
    """Convert relative x86 instruction displacements as Inno Setup 6.7.4 does."""
    result = bytearray(block)
    next_offset = 0
    while instruction := BRANCH.search(result, next_offset, len(result) - 1):
        displacement = instruction.start() + 1
        next_offset = displacement + 4
        if result[displacement + 3] not in (0, 255):
            continue
        relative = int.from_bytes(result[displacement:displacement + 3], "little")
        if relative & 0x800000:
            result[displacement + 3] ^= 255
        absolute = (relative + position + next_offset) & 0xffffff
        result[displacement:displacement + 3] = absolute.to_bytes(3, "little")
    return result


def member_stream(stream, optimize):
    compressor = zlib.compressobj(1, zlib.DEFLATED, 15)
    position = 0
    while block := stream.read(65536):
        source = map_branch_offsets(block, position) if optimize else block
        if compressed := compressor.compress(source):
            yield compressed
        position += len(block)
    if compressed := compressor.flush():
        yield compressed


def restore(base_path, recovery_path, destination):
    with zipfile.ZipFile(recovery_path) as recovery, zipfile.ZipFile(base_path) as base:
        recipe = json.loads(recovery.read("plan.json"))
        if zlib.ZLIB_RUNTIME_VERSION != recipe["zlib"]:
            raise RuntimeError(f"Need zlib {recipe['zlib']}, got {zlib.ZLIB_RUNTIME_VERSION}")
        if digest(base_path) != recipe["base_sha256"]:
            raise ValueError("Public v1.4.0 base checksum does not match.")
        temporary = destination.with_suffix(destination.suffix + ".partial")
        with temporary.open("wb") as out, recovery.open("literal.bin") as literal:
            for offset, length, member, optimize in recipe["offsets"]:
                if out.tell() > offset:
                    raise ValueError("Overlapping recovery ranges.")
                out.write(literal.read(offset - out.tell()))
                if out.tell() != offset:
                    raise ValueError("Truncated literal block.")
                with base.open(member) as stream:
                    for compressed in member_stream(stream, optimize):
                        out.write(compressed)
                if out.tell() != offset + length:
                    raise ValueError(f"Inno compressed size differs for {member}")
            while block := literal.read(1024 * 1024):
                out.write(block)
        actual = digest(temporary)
        if actual != recipe["target_sha256"] or temporary.stat().st_size != recipe["target_size"]:
            raise ValueError(f"Installer checksum mismatch: {actual}")
        temporary.replace(destination)
    return actual


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Restore the exact code-signed YRTMusic v1.4.1 x64 Setup bytes.")
    parser.add_argument("base", type=Path)
    parser.add_argument("recovery", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print(restore(args.base, args.recovery, args.output))
