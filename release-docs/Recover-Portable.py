import argparse
import hashlib
import json
from pathlib import Path
import zipfile
import zlib


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def member_stream(stream):
    coder = zlib.compressobj(2, zlib.DEFLATED, -15)
    while block := stream.read(8192):
        yield coder.compress(block)
    yield coder.flush()


def restore(base_path, recovery_path, destination, variant="portable"):
    with zipfile.ZipFile(recovery_path) as recovery, zipfile.ZipFile(base_path) as base:
        plan = json.loads(recovery.read("plan.json"))
        if zlib.ZLIB_RUNTIME_VERSION != plan["zlib"]:
            raise RuntimeError(f"Need zlib {plan['zlib']}, got {zlib.ZLIB_RUNTIME_VERSION}")
        if digest(base_path) != plan["base_sha256"]:
            raise ValueError("Public v1.4.0 base checksum does not match.")
        target = destination.with_suffix(destination.suffix + ".partial")
        offsets = plan["offsets"]
        with target.open("wb") as out, recovery.open("literal.bin") as literal:
            for offset, length, member in offsets:
                if out.tell() > offset:
                    raise ValueError("Overlapping portable recipe entry.")
                out.write(literal.read(offset - out.tell()))
                if out.tell() != offset:
                    raise ValueError("Truncated literal block.")
                with base.open(member) as stream:
                    for compressed in member_stream(stream):
                        out.write(compressed)
                if out.tell() != offset + length:
                    raise ValueError(f"Compressed size differs for {member}")
            while block := literal.read(1024 * 1024):
                out.write(block)
        actual = digest(target)
        if actual != plan["target_sha256"] or target.stat().st_size != plan["target_size"]:
            raise ValueError(f"Reconstruction checksum mismatch: {actual}")
        target.replace(destination)
    return actual


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Restore exact locally signed YRTMusic v1.4.1 portable archive bytes.")
    parser.add_argument("base", type=Path)
    parser.add_argument("recovery", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print(restore(args.base, args.recovery, args.output))
