"""Rebuild the offline atlas from the pinned public MarkerSet records (Python 3)."""
import argparse
import base64
import hashlib
import itertools
import json
import math
import time
import urllib.request
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path


HERE = Path(__file__).resolve().parent
WORM = "Helltide_WurmAmbush"
LANDMARKS = {
    "Helltide_SuccubossSummon": "ritual",
    "UberSubzone_Chest_t3": "mystery",
    "UberSubzone_ChestGuardian": "steel",
}


def blob_hash(data):
    return hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()


def read_set(cache, name, sha):
    path = cache / name
    if path.is_file():
        raw = path.read_bytes()
        if blob_hash(raw) == sha:
            return json.loads(raw)
    url = f"https://api.github.com/repos/DiabloTools/d4data/git/blobs/{sha}"
    request = urllib.request.Request(url, headers={"Accept": "application/vnd.github.raw+json",
                                                    "User-Agent": "HellwormMap-atlas-builder"})
    for attempt in range(3):
        try:
            with urllib.request.urlopen(request, timeout=50) as response:
                raw = response.read()
            if blob_hash(raw) != sha:
                raw = base64.b64decode(json.loads(raw)["content"])
            if blob_hash(raw) != sha:
                raise ValueError(f"Unexpected Git blob for {name}")
            path.write_bytes(raw)
            return json.loads(raw)
        except OSError:
            if attempt == 2:
                raise
            time.sleep(attempt + 1)


def collect(region, cache):
    landmarks = defaultdict(list)
    worms = {}
    for name, sha in region["sets"].items():
        for marker in read_set(cache, name, sha)["tMarkerSet"]:
            for record in marker.get("ptBase", []):
                if record.get("__type__") != "MarkerSpawnLocData":
                    continue
                kind = record.get("gbidSpawnLocType", {}).get("name")
                if kind != WORM and kind not in LANDMARKS:
                    continue
                wp = marker["transform"]["wp"]
                # Isometric game world to the north-up map plane.
                pos = complex(wp["y"] - wp["x"], wp["y"] + wp["x"])
                if kind == WORM:
                    worms.setdefault(pos, (name, marker["nID"], wp["x"], wp["y"]))
                else:
                    landmarks[LANDMARKS[kind]].append(pos)
    return landmarks, worms


def pair_landmarks(src, dst, a, b, tolerance):
    pairs = []
    for kind, points in src.items():
        edges = sorted((abs(a * w + b - m), i, j)
                       for i, w in enumerate(points) for j, m in enumerate(dst[kind]))
        used_src, used_dst = set(), set()
        for error, i, j in edges:
            if error > tolerance:
                break
            if i not in used_src and j not in used_dst:
                pairs.append((points[i], dst[kind][j]))
                used_src.add(i)
                used_dst.add(j)
    return pairs


def fit(pairs):
    world = sum(w for w, _ in pairs) / len(pairs)
    image = sum(m for _, m in pairs) / len(pairs)
    a = sum((w - world).conjugate() * (m - image) for w, m in pairs)
    a /= sum(abs(w - world) ** 2 for w, _ in pairs)
    return a, image - a * world


def register(src, pixels):
    dst = {k: [complex(x, y) for x, y in values] for k, values in pixels.items()}
    best = []
    best_error = math.inf
    # Try pairs of ritual sites, then score independent landmarks by type.
    # Worm coordinates are deliberately absent from this fitting procedure.
    for u, v in itertools.combinations(src["ritual"], 2):
        for x, y in itertools.permutations(dst["ritual"], 2):
            a = (y - x) / (v - u)
            b = x - a * u
            if a.real <= 0 or abs(a.imag) > a.real * 0.2:
                continue
            pairs = pair_landmarks(src, dst, a, b, 22)
            if len(pairs) < 4:
                continue
            a, b = fit(pairs)
            pairs = pair_landmarks(src, dst, a, b, 9)
            error = sum(abs(a * w + b - m) ** 2 for w, m in pairs)
            if (len(pairs), -error) > (len(best), -best_error):
                best, best_error = pairs, error
    if len(best) < 5:
        raise ValueError("Insufficient independent landmark matches")
    a, b = fit(best)
    rms = math.sqrt(sum(abs(a * w + b - m) ** 2 for w, m in best) / len(best))
    return a, b, len(best), rms


def build(cache, output, evidence):
    sources = json.loads((HERE / "sources.json").read_text(encoding="utf-8"))
    root = ET.Element("atlas", build=sources["build"], revision=sources["revision"],
                      marker=WORM, date=sources["date"])
    rows = ["region\tset\tmarkerID\tworldX\tworldY\tmapX\tmapY\tinImage"]
    for region in sources["regions"]:
        image = HERE.parent / "maps" / (region["id"] + ".png")
        if hashlib.sha256(image.read_bytes()).hexdigest() != region["mapSha256"]:
            raise ValueError(f"Reference map differs from the landmark snapshot: {image.name}")
        refs, worms = collect(region, cache)
        a, b, anchors, rms = register(refs, region["landmarks"])
        width, height = region["size"]
        element = ET.SubElement(root, "region", id=region["id"], name=region["name"],
                                width=str(width), height=str(height), landmarks=str(anchors),
                                rms=f"{rms:.2f}", rawCount=str(len(worms)),
                                planeA=f"{a.real:.10f}", planeB=f"{a.imag:.10f}",
                                originX=f"{b.real:.8f}", originY=f"{b.imag:.8f}")
        inside = []
        for pos, (name, marker_id, wx, wy) in worms.items():
            m = a * pos + b
            visible = 0 <= m.real < width and 0 <= m.imag < height
            rows.append(f"{region['id']}\t{name}\t{marker_id}\t{wx:.6f}\t{wy:.6f}\t"
                        f"{m.real:.2f}\t{m.imag:.2f}\t{int(visible)}")
            if visible:
                inside.append(f"{m.real:.2f},{m.imag:.2f}")
        element.text = "\n" + "\n".join("    " + " ".join(inside[i:i + 6])
                                       for i in range(0, len(inside), 6)) + "\n  "
        print(f"{region['id']}: {len(inside)}/{len(worms)} in image, {anchors} landmarks, RMS {rms:.2f} px")
    ET.indent(root, space="  ")
    temp = output.with_suffix(".tmp")
    ET.ElementTree(root).write(temp, encoding="utf-8", xml_declaration=True)
    temp.replace(output)
    if evidence:
        evidence.write_text("\n".join(rows) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", required=True, type=Path, help="Folder for verified public JSON blobs")
    parser.add_argument("--output", type=Path, default=HERE.parent / "maps" / "atlas.xml")
    parser.add_argument("--evidence", type=Path, help="Optional TSV of every source marker and projection")
    args = parser.parse_args()
    args.cache.mkdir(parents=True, exist_ok=True)
    build(args.cache, args.output, args.evidence)
