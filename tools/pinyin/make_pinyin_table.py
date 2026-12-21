"""Builds src/BetterClipboard.Core/Search/PinyinTable.zst from four Unihan-derived files of mozillazg/pinyin-data (MIT).

Usage: python tools/pinyin/make_pinyin_table.py [--source DIR]
"""
import argparse
import os
import re
import sys
import tempfile
import unicodedata
import urllib.request

BASE_URL = "https://raw.githubusercontent.com/mozillazg/pinyin-data/master/"
FILES = ["kTGHZ2013.txt", "kXHC1983.txt", "kHanyuPinyin.txt", "kMandarin.txt"]
LINE = re.compile(r"^U\+([0-9A-Fa-f]{4,6}):\s*([^#\s]+)")


def plain(reading: str) -> str:
    out = []
    for ch in unicodedata.normalize("NFD", reading):
        if ch == "\u0308":
            out[-1] = "v"
        elif not unicodedata.combining(ch):
            out.append("g" if ch == "\u0261" else ch)
    return "".join(out).lower()


def load(source: str) -> dict:
    os.makedirs(source, exist_ok=True)
    table = {}
    for name in FILES:
        path = os.path.join(source, name)
        if not os.path.exists(path):
            urllib.request.urlretrieve(BASE_URL + name, path)
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                match = LINE.match(line)
                if not match or int(match.group(1), 16) > 0xFFFF:  # the matcher reads UTF-16 code units
                    continue
                code = int(match.group(1), 16)
                readings = table.setdefault(code, [])
                for reading in map(plain, match.group(2).split(",")):
                    if not re.fullmatch(r"[a-z]+", reading):
                        raise SystemExit(f"U+{code:04X}: unexpected reading {reading!r}")
                    if reading not in readings:
                        readings.append(reading)
    return table


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", default=os.path.join(tempfile.gettempdir(), "pinyin-data-src"))
    table = load(parser.parse_args().source)
    from compression import zstd  # Python 3.14

    data = "".join(f"{code:04X} {','.join(table[code])}\n" for code in sorted(table)).encode("ascii")
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    with open(os.path.join(root, "src", "BetterClipboard.Core", "Search", "PinyinTable.zst"), "wb") as handle:
        handle.write(zstd.compress(data, level=19))


if __name__ == "__main__":
    main()
