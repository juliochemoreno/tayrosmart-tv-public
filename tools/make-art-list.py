#!/usr/bin/env python3
"""Writes app/res/art.tsv, the works of the screen saver's art gallery: links only, the pictures stay on the museum's servers.

Source: the Cleveland Museum of Art Open Access API (https://openaccess-api.clevelandart.org), CC0 works only.
Chosen: paintings close to the TV's shape, so they fill the screen like a framed picture with little cropped, in the
museum's "print" size (at least 1920 px wide, a few MB); the museum's highlights first, then the most cited; at most two
by one artist and no title twice (album leaves share one).
Columns: museum, title, artist, date, width, height, image URL, page URL.

Usage: python3 tools/make-art-list.py [how many, default 80]
"""
import json
import os
import re
import sys
import urllib.parse
import urllib.request

API = 'https://openaccess-api.clevelandart.org/api/artworks/'
MUSEUM = 'Cleveland Museum of Art'
FIELDS = 'id,title,creation_date,creators,images,is_highlight,citations,url'
MIN_RATIO, MAX_RATIO = 1.5, 2.05      # near 16:9: filling the screen crops at most about 15 %
MIN_WIDTH = 1920                      # the TV's width, so nothing is enlarged
MAX_BYTES = 8 * 1000 * 1000
PER_ARTIST = 2


def fetch(skip, limit=500):
    query = urllib.parse.urlencode({'cc0': 1, 'has_image': 1, 'type': 'Painting', 'limit': limit, 'skip': skip, 'fields': FIELDS})
    req = urllib.request.Request(API + '?' + query, headers={'User-Agent': 'art-list-builder'})
    with urllib.request.urlopen(req, timeout=120) as res:
        return json.load(res)


def clean(text):
    return re.sub(r'\s+', ' ', (text or '').replace('\t', ' ')).strip()


def artist(work):
    creators = work.get('creators') or []
    if not creators:
        return ''
    # "Claude Monet (French, 1840–1926)" -> "Claude Monet"
    return clean(re.sub(r'\s*\(.*$', '', creators[0].get('description') or ''))


def main():
    count = int(sys.argv[1]) if len(sys.argv) > 1 else 80
    works, skip = [], 0
    while True:
        page = fetch(skip)
        works += page['data']
        skip += len(page['data'])
        if not page['data'] or skip >= page['info']['total']:
            break
    picked = []
    for w in works:
        pic = (w.get('images') or {}).get('print') or {}
        try:
            width, height, size = int(pic.get('width') or 0), int(pic.get('height') or 0), int(pic.get('filesize') or 0)
        except ValueError:
            continue
        if not pic.get('url') or width < MIN_WIDTH or not height or size > MAX_BYTES:
            continue
        if not MIN_RATIO <= width / height <= MAX_RATIO or not artist(w):
            continue
        picked.append((bool(w.get('is_highlight')), len(w.get('citations') or []), w, width, height, pic['url']))
    picked.sort(key=lambda p: (not p[0], -p[1], p[2]['id']))
    chosen, by_artist, titles = [], {}, set()
    for p in picked:
        name, title = artist(p[2]), clean(p[2].get('title')).lower()
        if by_artist.get(name, 0) >= PER_ARTIST or title in titles:
            continue
        by_artist[name] = by_artist.get(name, 0) + 1
        titles.add(title)
        chosen.append(p)
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'app', 'res', 'art.tsv')
    with open(out, 'w', encoding='utf-8') as f:
        for _, _, w, width, height, url in chosen[:count]:
            f.write('\t'.join([MUSEUM, clean(w.get('title')), artist(w), clean(w.get('creation_date')), str(width), str(height), url, w.get('url') or '']) + '\n')
    print('%d paintings read, %d fit a TV, %d after the artist and title limits, %d written to app/res/art.tsv'
          % (len(works), len(picked), len(chosen), min(count, len(chosen))))


if __name__ == '__main__':
    main()
