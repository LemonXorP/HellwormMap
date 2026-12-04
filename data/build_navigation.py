"""Extract outdoor waypoint anchors and territory outlines for the coordinate overlay."""
import argparse
import hashlib
import json
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
FILES = {
    "World/Sanctuary_Eastern_Continent.wrl.json": "f271b18aa72539120bf47fdbf632c9d16916ada519926a734284874f567ee791",
    "Global/global_markers.glo.json": "d7a01d9799f87cb885cd0971edb497bb43c0f74d4563a63709847ce15597ebb7",
}
PREFIXES = dict(Frac="fractured_peaks", Hawe="hawezar", Scos="scosglen", Step="dry_steppes",
                Kehj="kehjistan", Naha="nahantu", Skov="skovos")


def load(name, revision, cache):
    path = cache / Path(name).name
    if not path.is_file():
        url = f"https://raw.githubusercontent.com/DiabloTools/d4data/{revision}/json/base/meta/{name}"
        with urllib.request.urlopen(url, timeout=45) as response:
            data = response.read()
    else:
        data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != FILES[name]:
        raise ValueError(f"Unexpected data for {name}")
    if not path.is_file():
        path.write_bytes(data)
    return json.loads(data)


def build(cache, output):
    cache.mkdir(parents=True, exist_ok=True)
    revision = json.loads((ROOT / "data" / "sources.json").read_text(encoding="utf-8"))["revision"]
    world, markers = [load(name, revision, cache) for name in FILES]
    nav = ET.Element("navigation", revision=revision, world="Sanctuary_Eastern_Continent")
    regions = {prefix: ET.SubElement(nav, "region", id=region, prefix=prefix)
               for prefix, region in PREFIXES.items()}
    for border in world["arRegionBoundaries"]:
        name = border["snoTerritory"]["name"]
        polygon = ET.SubElement(regions[name[:4]], "border", name=name)
        polygon.text = " ".join(f"{p['x']:.3f},{p['y']:.3f}" for p in border["arPoints"])
    for content in markers["ptContent"]:
        for actor in content.get("arGlobalMarkerActors", []):
            if actor["eGizmoType"] != 4 or actor["snoWorld"]["__raw__"] != world["__snoID__"]:
                continue
            area = actor["snoLevelArea"]
            p = actor["tWorldTransform"]["wp"]
            ET.SubElement(regions[area["name"][:4]], "waypoint", name=area["name"],
                          area=str(area["__raw__"]), x=f"{p['x']:.4f}", y=f"{p['y']:.4f}")
    ET.indent(nav, space="  ")
    output.write_bytes(ET.tostring(nav, encoding="utf-8", xml_declaration=True) + b"\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=ROOT / "maps" / "navigation.xml")
    args = parser.parse_args()
    build(args.cache, args.output)
