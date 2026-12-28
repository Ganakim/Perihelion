"""Checks catalog.json the way Perihelion reads it. Run: python tools/check_catalog.py"""
import json, re, sys

PAGE = re.compile(r"https://(github\.com/[A-Za-z0-9-]{1,39}/[A-Za-z0-9_-][A-Za-z0-9_.-]{0,99}|www\.nexusmods\.com/spaceengineers2/mods/[0-9]{1,9})/?")
LIMITS = {"name": 60, "title": 80, "author": 60, "about": 300, "page": 200}
problems, seen = [], set()
for i, mod in enumerate(json.load(open("catalog.json", encoding="utf-8"))["mods"], 1):
    where = f"entry {i} ({mod.get('name', '?')})"
    for key, most in LIMITS.items():
        value = mod.get(key)
        if not isinstance(value, str) or not value.strip(): problems.append(f"{where}: {key} is missing")
        elif len(value) > most: problems.append(f"{where}: {key} is longer than {most} characters")
    if not re.fullmatch(r"[A-Za-z0-9_-]+", str(mod.get("name"))): problems.append(f"{where}: name must be the DLL's name without .dll")
    if not PAGE.fullmatch(str(mod.get("page"))): problems.append(f"{where}: page must be a GitHub project or a Space Engineers 2 page on Nexus Mods")
    if unknown := set(mod) - set(LIMITS) - {"tags"}: problems.append(f"{where}: unknown {', '.join(sorted(unknown))}")
    if str(mod.get("name")).lower() in seen: problems.append(f"{where}: listed twice")
    seen.add(str(mod.get("name")).lower())
print("\n".join(problems) or f"{len(seen)} mods, all good")
sys.exit(bool(problems))
