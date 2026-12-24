#!/usr/bin/env python3
"""Refresh the embedded fault catalog from Creality Print's built device manager.

    python scripts/make-creality-errors.py ../C3DSlicer/resources/web/deviceMgr/assets

Read only literal data, without running the web bundle. No slicer files are needed
when building or running Monitor.
"""
import ast
import json
from pathlib import Path
import re
import sys


def bundle(folder):
    for path in folder.glob("*.js"):
        source = path.read_text(encoding="utf-8")
        if "errorJson={" in source and "printerCode={" in source:
            yield source


def key(token):
    # Minifiers use numeric properties such as 95e4 for 950000.
    return str(int(float(token))) if re.fullmatch(r"\d+e\d+", token) else token


string = r'''(?:"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')'''


def translations(source, locale):
    start = source.index(locale + "={")
    end = re.search(r"\b[a-z]{2}_[A-Z]{2}=\{", source[start + 1:])
    section = source[start:start + 1 + end.start()]
    return {ast.literal_eval(k): ast.literal_eval(v)
            for k, v in re.findall(fr"({string}):({string})", section)}


def catalog(source):
    metadata = source.split("errorJson={", 1)[1].split("};function getErrorLookupKey", 1)[0]
    messages = source.split("printerCode={", 1)[1].split("},f039={", 1)[0]
    overrides = source.split("f039={", 1)[1].split("},modelErrors=", 1)[0]
    codes = {key(k): code for k, code in re.findall(r'(\w+):\{code:"([^"]*)"', metadata)}
    texts = {key(k): ast.literal_eval(v) for k, v in re.findall(fr"(\w+):({string})", messages)}
    en = translations(source, "en_GB")
    zh = translations(source, "zh_CN")

    def entry(code, text):
        return {"code": code, "en": en.get(text, text), "zh": zh.get(text, text)}

    # Match getErrorInfo: common messages come from printerCode, not metadata.content.
    common = {k: entry(code, texts[k]) for k, code in codes.items()}
    f039 = {k: entry(code, ast.literal_eval(text)) for k, code, text in
            re.findall(fr'(\w+):\{{code:"([^"]+)"[^}}]*?content:({string})', overrides)}
    if (len(common) < 400 or len(f039) < 10 or common["122"]["code"] != "FR0122"
            or len(en) < 800 or len(zh) < 800):
        raise ValueError("Unexpected device manager format. Check the catalog before updating.")
    for k, row in (common | f039).items():
        if row["zh"] == row["en"]:
            print(f"{k}: no distinct Chinese translation in device manager")
    return {"common": common, "F039": f039}


if __name__ == "__main__":
    source, = bundle(Path(sys.argv[1]))
    result = catalog(source)
    output = Path(__file__).resolve().parents[1] / "src/BambuBar.Core/Resources/creality-errors.json"
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(output, {name: len(rows) for name, rows in result.items()})
