# The video pack

Playing video on a parcel or a prim needs a video engine. The viewer does not carry one: it is an optional download (a "pack",
see the pack store in `core/Viewer.Core/Media/Packs/`), fetched only after the person agrees, with its size shown and its SHA-256
checked. With no pack installed the viewer loads no engine, starts no helper program and shows no media menu entries.

This page describes what the video pack holds and how it is made. The pack is built from VLC media player's Windows x64
release (libvlc 3.0.x).

## Licence rule

libvlc, libvlccore and most of VLC's plugins are licensed under the GNU Lesser General Public License, version 2.1 or later.
Some plugins are GPL, and some LGPL-labelled plugins contain a GPL library (libmad, libdvdread, FAAD2 and others). The pack
carries **only** plugins that are on a reviewed list and that state the LGPL themselves.

- `tools/media-pack/video-plugins.tsv` is the list. A row is `include` (copied) or `exclude` (never copied, with the reason). A plugin
  with no row is not copied. The list pins the VLC version and the SHA-256 of the release archive and of the source it was read
  against. A new VLC version needs the list read again.
- A VLC plugin states its licence as a sentence inside the file. `tools/build-video-pack.ps1` reads it from the bytes of every plugin
  it copies and stops, before writing anything, on a plugin that states the GPL, states both, or states nothing.
- A library inside an included plugin has its own licence, which the plugin's sentence does not cover. The list's note names the
  libraries that were identified in each plugin, with their published licences; it may not be complete. The FFmpeg recipe in the
  VLC 3.0.24 source release (`contrib/src/ffmpeg/rules.mak`) does not pass `--enable-gpl`; the shipped binary carries no configuration
  string, so that rests on the recipe.
- The build also compares `libvlc.dll`'s file version, when the file carries one, with the version the list pins, and checks that
  `libvlccore.dll` states the LGPL. (`libvlc.dll` itself carries no licence sentence to check.)

## Making a pack

Download VLC's Windows x64 zip and the source tarball of the same release from VideoLAN, check their SHA-256 against the list,
extract both, then run:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-video-pack.ps1 -VlcFolder <extracted vlc> -SourceFolder <extracted source> -Output <new empty folder> -Zip <new zip>
```

The output folder holds `libvlc.dll`, `libvlccore.dll`, the listed plugins under `plugins\`, `LICENSES\COPYING.LIB`, `NOTICE.txt`,
`SOURCE.txt` (where the exact source of these binaries is) and `plugin-licences.tsv`. With `-Zip` the script prints the zip's size and
SHA-256 for the pack manifest. Nothing is overwritten or deleted: an output folder with files in it is refused.

`tools\build-video-pack.ps1 -Verify <pack folder>` checks a pack again: every file must be one the list allows and every plugin must
still state the LGPL.

## What is not here yet

The helper program does not load libvlc yet; the pack is not offered in a manifest, and H.264 decoding (the avcodec plugin is in the
pack) has not been shown on a real file. TLS for https streams is left out until the GnuTLS parts have been read for their licences.
The notices of the BSD and MIT libraries inside the plugins still have to be added to the pack.
