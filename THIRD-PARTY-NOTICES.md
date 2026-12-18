# Third-party notices

TayroSmart TV is released under the MIT License (see `LICENSE`). It includes or adapts the following, under their own terms.

## Vetro

`app/GuideReply.cs`, `app/NumberEntry.cs` and `app/UsbSources.cs` are ported from [Vetro](https://github.com/andrearicci93/vetro); other parts
follow its tuner and launcher (see the comments that name it).

```
MIT License

Copyright (c) 2026 Vetro contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Quiet Tizen

The native signatures in `app/QuickSettings.cs` follow [Quiet Tizen](https://github.com/jss8649/quiet-tizen).

```
MIT License

Copyright (c) 2026 Quiet Tizen contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Wallpapers

The photos in `app/res/wallpapers/` are from [Unsplash](https://unsplash.com), under the
[Unsplash License](https://unsplash.com/license), except `earth.jpg` (NASA, public domain). Photographers: Anders Jildén
(coast), Jms (valley-snow), Johannes Plenio (forest), Jonatan Pie (aurora, night-sky), Stefan Stefancik (milky-way),
Su San Lee (kyoto), Urban Vintage (hills), Wil Stewart (waterfall). The settings show each credit next to the picture.
The pattern wallpapers (`pattern-*.jpg`) are drawn by `tools/make-patterns.swift` and are covered by the MIT License.

## Art gallery

The screen saver's art gallery shows paintings from the [Cleveland Museum of Art](https://www.clevelandart.org)'s Open
Access collection, which the museum releases under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). The app
ships only the list in `app/res/art.tsv` (titles, artists, dates and links, made by `tools/make-art-list.py` from the
museum's [Open Access API](https://openaccess-api.clevelandart.org)); the pictures are fetched from the museum's servers.

It also shows well-known paintings and prints from [The Metropolitan Museum of Art](https://www.metmuseum.org)'s Open
Access collection and the [Art Institute of Chicago](https://www.artic.edu)'s public-domain collection, both released
under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). The app ships only the list in `app/res/art-famous.tsv`
(picked by hand on 2026-12-18 from the museums' public APIs, each marked public domain by the museum, landscape, at
least 1686 px wide); the pictures are fetched from the museums' servers.

## Inter

The Inter typeface in `app/res/fonts/` is licensed under the SIL Open Font License 1.1: see `app/res/fonts/OFL-Inter.txt`.

## Logos and trademarks

The app and channel logos in `app/res/tiles/` and `app/res/channels/` are trademarks of their owners, shown only to
identify their apps and channels. They are not covered by the MIT License.
