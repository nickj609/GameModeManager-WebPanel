# Makes src/GmmPanel/Data/skins3d.json: which WeaponPaints skins have a 3D model in LielXD's CS2-WeaponPaints-Website. Run it
# again after that project or WeaponPaints adds skins, from the repository's root: python tools/skins3d.py
import json
import re
import urllib.request

REPO = "LielXD/CS2-WeaponPaints-Website"
SKINS = "https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/main/website/data/skins_en.json"


def read(url):
    request = urllib.request.Request(url, headers={"User-Agent": "skins3d"})
    with urllib.request.urlopen(request) as answer:
        return json.load(answer)


commit = read(f"https://api.github.com/repos/{REPO}/commits/main")["sha"]
tree = read(f"https://api.github.com/repos/{REPO}/git/trees/{commit}?recursive=1")
if tree["truncated"]:
    raise SystemExit("GitHub cut the file list short: nothing written")
files = {f["path"] for f in tree["tree"] if f["type"] == "blob"}
skins = read(SKINS)
names = {str(s["weapon_defindex"]): s["weapon_name"] for s in skins}
legacy = {(str(s["weapon_defindex"]), str(s["paint"])) for s in skins if s["legacy_model"]}
for path in files:   # Gloves go by their number
    if found := re.fullmatch(r"src/\[models\]/(\d+)\.glb", path):
        names.setdefault(found[1], found[1])

rows = []
for weapon, name in sorted(names.items(), key=lambda n: int(n[0])):
    if f"src/[models]/{name}.glb" not in files:
        continue
    # 1 = webp textures, 2 = a metal map, 4 = made for the old model (Data/Skins3d.cs)
    paints = {0: 4 if (weapon, "0") in legacy else 0}
    for path in sorted(files):   # Where a finish has both, webp comes last and wins: it's smaller
        if found := re.fullmatch(r"src/\[textures\]/" + re.escape(name) + r"/(\d+)\.(png|webp)", path):
            metal = f"src/[textures]/{name}/{found[1]}_metal.{found[2]}" in files
            paints[int(found[1])] = (found[2] == "webp") | metal << 1 | ((weapon, found[1]) in legacy) << 2
    entry = {"model": name, "paints": {str(p): int(paints[p]) for p in sorted(paints)}}
    rows.append(f'    "{weapon}": ' + json.dumps(entry, separators=(",", ":")))

with open("src/GmmPanel/Data/skins3d.json", "w", newline="\n") as out:
    out.write(f'{{\n  "commit": "{commit}",\n  "weapons": {{\n' + ",\n".join(rows) + "\n  }\n}\n")
print(f"{len(rows)} weapons, commit {commit[:8]}")
