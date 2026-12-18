#!/usr/bin/env python3
"""Writes app/res/aerials.tsv, the screen saver's aerial videos: links only, the clips stream from Apple's servers.

Source: Apple's first Apple TV aerial set (55 clips, 1080p H.264), listed in entries.json on a1.phobos.apple.com.
That set is served over plain HTTP. The newer set on sylvan.apple.com only answers over HTTPS under Apple's own
certificate authority, which Samsung TVs do not trust, so the TV's player cannot open it.
Columns: place, kind, time of day (day or night), clip URL.

Usage: python3 tools/make-aerials-list.py
"""
import json
import os
import urllib.request

ENTRIES = 'http://a1.phobos.apple.com/us/r1000/000/Features/atv/AutumnResources/videos/entries.json'


def main():
    req = urllib.request.Request(ENTRIES, headers={'User-Agent': 'aerials-list-builder'})
    with urllib.request.urlopen(req, timeout=60) as res:
        groups = json.load(res)
    clips, seen = [], set()
    for group in groups:
        for clip in group.get('assets') or []:
            url = clip.get('url') or ''
            if not url.startswith('http://') or url in seen:
                continue
            seen.add(url)
            place = (clip.get('accessibilityLabel') or '').replace('\t', ' ').strip()
            time = 'night' if clip.get('timeOfDay') == 'night' else 'day'
            clips.append((place, time, url))
    clips.sort()
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'app', 'res', 'aerials.tsv')
    with open(out, 'w', encoding='utf-8') as f:
        for place, time, url in clips:
            f.write('\t'.join([place, 'aerial', time, url]) + '\n')
    print('%d clips written to app/res/aerials.tsv' % len(clips))


if __name__ == '__main__':
    main()
