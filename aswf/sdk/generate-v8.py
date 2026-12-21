"""Instantiate the shared C and Java codecs with v8 symbols and record signatures."""
from pathlib import Path
import re
import sys


def convert(text):
    text = text.replace("aswf7", "aswf8").replace("ASWF7", "ASWF8")
    for record in ("ASW", "ROW", "END", "BLK", "CKP", "STA", "DIF"):
        old, new = record + "7", record + "8"
        text = text.replace(old, new)
        # Some hot paths compare the complete little-endian word.
        old_word = int.from_bytes(old.encode(), "little")
        new_word = int.from_bytes(new.encode(), "little")
        text = re.sub(f"0x{old_word:x}", f"0x{new_word:x}", text, flags=re.I)
    return text


def generate(src, dest, version=None):
    text = convert(src.read_text(encoding="utf-8"))
    if src.suffix == ".java":
        text = text.replace("package aswf;", "package aswf8;")
    if version:
        if text.count(version + "7") != 1:
            raise ValueError(f"Missing version declaration in {src}")
        text = text.replace(version + "7", version + "8")
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(text, encoding="utf-8")


if __name__ == "__main__":
    root = Path(__file__).resolve().parent
    out = Path(sys.argv[1]).resolve()
    for src in (root / "java/src/main/java/aswf").glob("*.java"):
        generate(src, out / "java/aswf8" / src.name,
                 "static final int MAJOR = " if src.name == "Codec.java" else None)
    for src in (root / "c").glob("aswf7*"):
        generate(src, out / "c" / src.name.replace("aswf7", "aswf8"),
                 "#define ASWF8_FORMAT_MAJOR " if src.name == "aswf7_writer.h" else None)
    (out / "c/aswf8_fields.h").write_bytes((root / "c/aswf8_fields.h").read_bytes())
