"""The interface texts in other languages: src/BetterClipboard.Core/Localization/{es,he,ru,zh-Hans}.json.

A text's key is its English, as the code has it: UiText.Translate("Paste"), UiText.Format($"Add to {name}") with the key
"Add to {0}", UiText.Plural(n, $"{n:N0} item", $"{n:N0} items") with a key per form ("{0:N0} items#one"), and
{l:Tr Text='Paste'} in markup. Without a translation a text shows in English.

  python dev/catalog.py check            lists gaps, leftovers and broken translations; exit code 1 when there are any
  python dev/catalog.py missing          prints the gaps as JSON to fill in
  python dev/catalog.py add FILE         takes such JSON: {"Paste": {"es": "Pegar", ...}, ...}
  python dev/catalog.py rename OLD NEW   keeps the translations of a text whose English changed
  python dev/catalog.py prune            removes what the code no longer has
"""
import html
import json
import re
import sys
from pathlib import Path

SOURCES = Path(__file__).resolve().parents[1] / "src"
CATALOGS = SOURCES / "BetterClipboard.Core" / "Localization"
FORMS = {"ru": ("one", "few", "other"), "zh-Hans": ("other",)}

# Texts that reach UiText through a table.
TABLES = {
    "GroupIconCatalog.cs": r'new\("[^"]*", "([^"]+)"\)',
    "PanelShortcuts.cs": r'new\(\w+, "([^"]+)"|^        \("([^"]+)",$',
}
TOKEN = re.compile(r'//[^\n]*|/\*.*?\*/|\'(?:\\.|[^\'\\])+\'|(?P<raw>\$*"{3,})|(?P<start>[$@]{0,2}")', re.S)
ESCAPES = {"n": "\n", "r": "\r", "t": "\t", "0": "\0"}


def forms(tag):
    return FORMS.get(tag, ("one", "other"))


def read_string(code, start, found, blank):
    """Reads the string at start and adds it as (start, end, key); a value inside braces becomes its number and stays in blank."""
    quote = code.index('"', start)
    prefix, i, text, values, literal = code[start:quote], quote + 1, [], 0, start
    while code[i] != '"' or ("@" in prefix and code[i + 1] == '"'):
        if code[i] == '"':
            text.append('"')
            i += 2
        elif code[i] == "\\" and "@" not in prefix:
            if code[i + 1] == "u":
                text.append(chr(int(code[i + 2:i + 6], 16)))
                i += 6
            else:
                text.append(ESCAPES.get(code[i + 1], code[i + 1]))
                i += 2
        elif code[i] in "{}" and "$" in prefix and code[i + 1] == code[i]:
            text.append(code[i] * 2)
            i += 2
        elif code[i] == "{" and "$" in prefix:
            end, shape = read_value(code, i + 1, found, blank)
            text.append(f"{{{values}{shape}}}")
            values += 1
            erase(blank, literal, i)
            erase(blank, end - 1 - len(shape), end - 1)
            i = literal = end
        else:
            text.append(code[i])
            i += 1
    erase(blank, literal, i + 1)
    found.append((start, i + 1, "".join(text)))
    return i + 1


def erase(blank, start, end):
    blank[start:end] = " " * (end - start)


def read_value(code, i, found, blank):
    """Skips an expression in braces. Returns where it ends and its alignment and format, such as ":N0"."""
    depth, shape = 0, None
    while depth or code[i] != "}":
        token = TOKEN.match(code, i)
        if shape is None and token:
            if token["start"]:
                i = read_string(code, i, found, blank)
            else:
                erase(blank, i, token.end())
                i = token.end()
            continue
        if code[i] in "([{":
            depth += 1
        elif code[i] in ")]}":
            depth -= 1
        elif depth == 0 and shape is None and (code[i] == "," or (code[i] == ":" and ":" not in (code[i - 1], code[i + 1]))):
            shape = i
        i += 1
    return i + 1, "" if shape is None else code[shape:i]


def read_code(code):
    """Every string as (start, end, key), and the code with comments and strings blanked out, but not the values in a string."""
    found, i, blank = [], 0, list(code)
    while token := TOKEN.search(code, i):
        if token["start"]:
            i = read_string(code, token.start(), found, blank)
        else:
            i = code.index(token["raw"].lstrip("$"), token.end()) + len(token["raw"].lstrip("$")) if token["raw"] else token.end()
            erase(blank, token.start(), i)
    return found, "".join(blank)


def arguments(blank, i):
    """The arguments of a call whose parenthesis ends before i, as (start, end)."""
    depth, start, result = 0, i, []
    while True:
        if depth == 0 and blank[i] in ",)":
            result.append((start, i))
            start = i + 1
            if blank[i] == ")":
                return result
        depth += (blank[i] in "([{") - (blank[i] in ")]}")
        i += 1


def outermost(found, start, end):
    """The strings between two places that are not inside another string's braces."""
    inside = [f for f in found if start <= f[0] and f[1] <= end]
    return [text for a, b, text in inside if not any(o[0] < a and b < o[1] for o in inside)]


def scan():
    """The keys the code translates, with a file that has them; "#" ends the key of a plural."""
    needed = {}
    for path in sorted([*SOURCES.rglob("*.cs"), *SOURCES.rglob("*.xaml")]):
        if {"obj", "bin"} & set(path.parts) or not path.is_file():
            continue
        code = path.read_text(encoding="utf-8-sig")
        if path.suffix == ".xaml":
            for text in re.findall(r"\{l:Tr Text=(?:'([^']*)'|&quot;(.*?)&quot;)\}", code):
                needed[html.unescape(text[0] or text[1])] = path.name
            continue
        found, blank = read_code(code)
        for match in re.finditer(TABLES.get(path.name, r"(?!)"), code, re.M):
            needed[next(group for group in match.groups() if group)] = path.name
        for call in re.finditer(r"\bUiText\.(Translate|Format|Plural)\(", blank):
            ends = arguments(blank, call.end())
            # Of a plural, the last argument is the key.
            start, end = ends[-1] if call[1] == "Plural" else (ends[0][0], ends[-1][1])
            for text in outermost(found, start, end):
                needed[text + "#" * (call[1] == "Plural")] = path.name
    return needed


def load():
    return {path.stem: json.loads(path.read_text(encoding="utf-8")) for path in sorted(CATALOGS.glob("*.json"))}


def save(catalogs):
    for tag, catalog in catalogs.items():
        ordered = {key: catalog[key] for key in sorted(catalog, key=lambda key: (key != "$language", key))}
        (CATALOGS / f"{tag}.json").write_text(json.dumps(ordered, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")


def values_in(text):
    return set(re.findall(r"\{(\d+)", text.replace("{{", "")))


def gaps(catalogs, needed):
    """{English: {language: ""}}; the forms of a plural count one by one."""
    result = {}
    for text in needed:
        for tag, catalog in catalogs.items():
            for key in [text + form for form in forms(tag)] if text.endswith("#") else [text]:
                if key not in catalog:
                    result.setdefault(key, {})[tag] = ""
    return result


def leftovers(catalogs, needed):
    for tag, catalog in catalogs.items():
        for key in catalog:
            family, sharp, form = key.rpartition("#")
            is_used = key in needed or (sharp and family + "#" in needed and form in forms(tag))
            if key != "$language" and not is_used:
                yield tag, key


def main():
    command, *rest = sys.argv[1:] or ["--help"]
    if command not in ("check", "missing", "add", "rename", "prune"):
        print(__doc__)
        return 0 if command in ("--help", "-h") else 2
    sys.stdout.reconfigure(encoding="utf-8")
    catalogs = load()
    needed = scan()
    if command == "missing":
        print(json.dumps(gaps(catalogs, needed), ensure_ascii=False, indent=2))
    elif command == "add":
        for key, translations in json.loads(Path(rest[0]).read_text(encoding="utf-8")).items():
            for tag, text in translations.items():
                if text:
                    catalogs[tag][key] = text
        save(catalogs)
    elif command == "rename":
        for catalog in catalogs.values():
            for key in [key for key in catalog if key == rest[0] or key.rpartition("#")[0] == rest[0]]:
                catalog[rest[1] + key[len(rest[0]):]] = catalog.pop(key)
        save(catalogs)
    elif command == "prune":
        for tag, key in list(leftovers(catalogs, needed)):
            del catalogs[tag][key]
        save(catalogs)
    else:
        problems = [f"{', '.join(tags)}: missing: {key}" for key, tags in gaps(catalogs, needed).items()]
        problems += [f"{tag}: not in the code: {key}" for tag, key in leftovers(catalogs, needed)]
        problems += [
            f"{tag}: other values than the English: {key}"
            for tag, catalog in catalogs.items() for key, text in catalog.items()
            if key != "$language" and not values_in(text) <= values_in(key)
        ]
        print("\n".join([*problems, f"{len(needed)} texts, {len(catalogs)} languages, {len(problems)} problem(s)"]))
        return 1 if problems else 0
    return 0


if __name__ == "__main__":
    sys.exit(main())
