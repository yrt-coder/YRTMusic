"""YRT-GPT. Read only text distribution metadata from a verified PyInstaller archive.
Format reference: https://github.com/pyinstaller/pyinstaller/blob/develop/PyInstaller/archive/readers.py
No Python bytecode is unmarshalled or executed; no files are extracted.
"""
import email
import hashlib
import json
from pathlib import Path
import struct
import sys
import zlib

exe = Path(sys.argv[1])
blob = exe.read_bytes()
marker = blob.rfind(b"MEI\x0c\x0b\x0a\x0b\x0e")
if marker < 0:
    raise ValueError("Missing archive marker")
magic, total, table_start, table_size, py_version, python_dll = struct.unpack_from("!8sIIII64s", blob, marker)
base = marker + 88 - total
if not (0 <= base < len(blob)) or table_size > 8 * 1024 * 1024:
    raise ValueError("Invalid archive bounds")
cursor, end = base + table_start, base + table_start + table_size
distributions = []
interesting = []
while cursor < end:
    size, offset, packed, plain, compressed, kind = struct.unpack_from("!IIIIBc", blob, cursor)
    if size < 18 or cursor + size > end:
        raise ValueError("Invalid table entry")
    name = blob[cursor+18:cursor+size].rstrip(b"\0").decode("utf-8")
    cursor += size
    if name.lower().endswith(".dist-info/metadata") or name.lower().endswith(".dist-info\\metadata"):
        if plain > 2 * 1024 * 1024 or packed > 2 * 1024 * 1024 or base+offset+packed > len(blob):
            raise ValueError("Invalid text metadata size")
        data = blob[base+offset:base+offset+packed]
        if compressed:
            data = zlib.decompress(data)
        if len(data) != plain:
            raise ValueError("Metadata length mismatch")
        metadata = email.message_from_bytes(data)
        distributions.append({"name":metadata.get("Name"),"version":metadata.get("Version"),
                              "license":metadata.get("License-Expression") or metadata.get("License"),
                              "projectUrls":metadata.get_all("Project-URL") or [],
                              "homePage":metadata.get("Home-page"),"requiresDist":metadata.get_all("Requires-Dist") or []})
    elif any(term in name.lower() for term in ("dist-info", "libcurl", "crypto", "ssl", "certifi", "cffi", "pyinstaller")):
        interesting.append(name)
result={"editor":"YRT-GPT","executableSha256":hashlib.sha256(blob).hexdigest().upper(),
        "pythonArchiveVersion":py_version,"metadataRecords":distributions,"interestingArchiveNames":interesting,
        "networkUsed":False,"bytecodeExecuted":False,"filesExtracted":False}
Path(sys.argv[2]).write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")
print(json.dumps({"metadataCount":len(distributions),"packages":[d["name"]+"=="+d["version"] for d in distributions]}))
