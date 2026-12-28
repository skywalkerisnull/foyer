#!/usr/bin/env python3
"""Makes src/Foyer.Host/Weather/towns.tsv, by hand and seldom, from two GeoNames files (CC BY 4.0, https://www.geonames.org/export/):

    curl -O https://download.geonames.org/export/dump/cities500.zip
    curl -O https://download.geonames.org/export/dump/admin1CodesASCII.txt
    python3 -I tools/towns/make.py cities500.zip admin1CodesASCII.txt > src/Foyer.Host/Weather/towns.tsv

Australian places, the biggest first: id, name, state, latitude and longitude in tenths of a degree, metres above the sea to the nearest 50.
"""
import sys
import zipfile
from decimal import ROUND_HALF_UP, Decimal


def rounded(value, by):
    return int((Decimal(value) / Decimal(by)).quantize(Decimal(1), ROUND_HALF_UP))


places, regions = sys.argv[1:]
with open(regions, encoding="utf-8") as lines:
    states = {code: name for code, name, *_ in (line.split("\t") for line in lines)}
with zipfile.ZipFile(places) as file:
    rows = [line.split("\t") for line in file.read("cities500.txt").decode("utf-8").splitlines()]
for row in sorted((r for r in rows if r[8] == "AU" and f"AU.{r[10]}" in states), key=lambda r: (-int(r[14]), int(r[0]))):
    print(row[0], row[1], states[f"AU.{row[10]}"], rounded(row[4], "0.1"), rounded(row[5], "0.1"), max(0, rounded(row[16], 50) * 50), sep="\t")
