# The video pack

Playing video on a parcel or a prim needs a video engine. The viewer does not carry one: it is an optional download (a "pack",
see the pack store in `core/Viewer.Core/Media/Packs/`), fetched only after the person agrees, with its size shown and its SHA-256
checked. With no pack installed the viewer loads no engine and starts no helper program; a face with video says so on hover and, on a click, offers the download. The list of packs the
viewer can offer is built into it (`EmbeddedPackManifest`): https addresses only, and no development setting can replace it in a release
build. A release whose list holds no pack makes no offer, no hover note and no message. With a video pack listed for the system, a click on a
face with video offers the download, and once the pack is in, the face goes on to the question about its site.

Every release package, and the shipping build made for local use, carries the media helper program (both add it through `tools/add-media-helper.ps1`) (four files, about 250 KB, in the runtime folder of the export, where it runs on the
export's own .NET runtime and brings none). It is a release build and takes no command-line switch. It is not started, and no engine is
loaded, until a video pack is installed; once it is, a click on a face with video starts it.

This page describes what the video pack holds and how it is made. The pack is built from VLC media player's Windows x64
release (libvlc 3.0.x).

## What the helper can and cannot touch

On Windows the program that plays video (`Viewer.MediaHelper`) runs with less than your own rights, because it reads data from sites the viewer does not control. It runs at low integrity with a restricted token: no administrator or other extra groups, and no privileges beyond passing through folders. It can write only in the `media-helper` folder the viewer makes for it in its data folder, in the memory it shares with the viewer for the picture, and in the unusual thing that is itself of low integrity and lets everyone write; your documents and settings, and the places other low-integrity programs may write to, are closed to it. It is **not** shut off from reading or from the network: it can read what you can read (including your files and the installed video pack) and can make network connections. If Windows will not start it this way, it is not started with your normal rights instead: the viewer says the video can't play and its log says why (`media.helper.start-refused`). On Linux the program runs with your own rights.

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
- `tools/media-pack/video-libraries.tsv` names each library inside the included plugins (name, version, licence, source address and
  the SHA-512 of its source file, taken from VLC 3.0.24's own contrib recipes and `SHA512SUMS`), and the notice file each one must ship
  with. The notice is the library's own licence and copyright text, kept exactly as its source has it, in `tools/media-pack/notices/`.
  An included plugin whose list note says it "embeds" something must be named by a library row. The build stops, before writing
  anything, when a library has no notice file or an empty one; the pack carries each notice byte for byte under
  `LICENSES/third-party/` with a `library-licences.tsv`, and `-Verify` compares them again. `-CheckList` reads only the two lists.
  Whether the Windows release was built from exactly the contrib versions the source's recipes name is not confirmed.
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

## The manifest entry and where the hashes come from

`tools/media-pack/video-pack-manifest.json` is the pack's entry in the format the pack store reads (`id` video, `platform` win-x64, size and
SHA-256 of the zip that `build-video-pack.ps1 -Zip` printed). Its `url` is the address of the published zip (the release `video-pack-3.0.24-4` on the viewer's GitHub repository; GitHub hands the download on to its own https download host, which the store follows over https only), and the entry is the one built into the viewer (`EmbeddedPackManifest`; a test keeps the two equal). The zip is reproducible: the script writes the entries in ordinal order with one fixed
time stamp (midnight, 1 January 2000), so the same inputs give the same zip byte for byte, in any folder and at any time, and a rebuild has the
hash the entry holds. (It holds for the same .NET compression code; a different Windows PowerShell or .NET runtime may deflate to other bytes,
and then the entry is made again from the zip that is published.) A test builds a small pack twice and compares the zips, and another compares
the entry with the zip when `NV_VIDEO_PACK_ZIP` names it.

The hashes that pin the inputs (`@archive-sha256` and `@source-sha256` in `tools/media-pack/video-plugins.tsv`) were checked against VideoLAN's
signed release, not only against the `.sha256` files the download mirrors serve: `gpg --verify` of each archive's `.asc` (fetched through the
mirror redirect, which does not matter for a signature) with VideoLAN's release signing key 2026, fingerprint
`A341 FD76 84DB C1FF D69B C25A 1D77 C0AE 835B 911E`, fetched from VideoLAN's own site. Both archives gave a good signature and the SHA-256 the list
pins. The key itself is trusted by the address it came from; a second source for its fingerprint was not found.

## What a release of the pack carries

A release that offers the pack for download carries five files: the pack zip, VLC's own source archive (the file that `@source` in
`tools/media-pack/video-plugins.tsv` pins), one bundle of the libraries' source archives, the source offer, and the test clip. Every source archive the
offer names is in that same release. The bundle is made by `make-source-bundle.ps1` from the source archives kept under the names
`<Name>-<Version>.archive`; it checks each one against its SHA-512 in `video-libraries.tsv` before it stores it, byte for byte, under its original file
name (the last part of its source address, for example `ffmpeg-8.1.2.tar.xz`), in a zip with a fixed
order, no compression and one fixed time stamp (so two builds give the same bytes). Its first entry, `SOURCES.txt`, lists each file's name and SHA-512
(`sha512sum -c SOURCES.txt` checks the unpacked files):

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\media-pack\make-source-bundle.ps1 -PackVersion <version> -SourceFolder <folder of kept archives> -Out <new file>.zip
```

The source offer is a text file made from the two lists alone:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\media-pack\make-source-offer.ps1 -PackVersion <version> -Out <new file>.txt
```

It says that every source archive it names is in the same release, names VLC's source archive with its SHA-256 and the bundle, and gives for each library in
`video-libraries.tsv` the version, license, original file name (the name in the bundle) and SHA-512; the original source address stays in the text as information. It cannot
say anything the lists do not. The same lists always give the same bytes, and an existing output file is refused. Before a release is made, run
`build-video-pack.ps1 -Verify` on the exact zip's folder, and check the Windows signature of every DLL in it (`Get-AuthenticodeSignature`): the files are
VideoLAN's unmodified, so each must read as valid with VideoLAN as the signer.
The release text lists each file with its size and SHA-256, and the manifest entry is made from the zip that is published (see the previous section).

## The helper and the test clip

The media helper loads `libvlc` from the pack folder it is told (`pack <folder>`), plays an http or https address on a surface (`playurl <id> <loop> <address>`) through
libvlc's memory callbacks, writes each picture into the surface's shared picture, and answers `ended <id> frames=N samples=N rms=N` (the sound is
handed to the viewer's own mixer, which plays it). A face's media entry carries no type, so the viewer sorts a face's address before anything is requested: a video file ending
(`.mp4`, `.webm` and so on) is played as above; a page, picture or document ending (`.html`, `.jpg`, `.pdf` and so on) is not offered to the engine; any other
address (no ending, a stream or watch address, a playlist) is asked about like a video and, once the person has allowed its site, sent as
`playjudged <id> <loop> <address>`. For that command the helper's gate reads the status and `Content-Type` of the site's answer: a success (any 2xx, or 101) whose type is `video/*`,
`application/ogg` or `application/mp4` passes to the engine, and so does a redirect that names where it goes (the next address is judged the same way). A page, a
playlist, a generic type such as `application/octet-stream`, a missing type, a type header that is repeated or joins several types with commas, any 4xx or 5xx
answer and a redirect with no `Location` do not, and not one byte of that answer reaches the engine. The helper says `refused <id> notvideo <address>` for a page, a type that is not video or a missing type, and `refused <id> erroranswer <address>` for a 4xx or 5xx answer or a redirect with no `Location`; the viewer tells the person in plain words, with its own wording for each.
This is stricter than the ending test for the unknown case on purpose: the site must positively say video. (Sniffing the first bytes of an unlabelled
answer is not done.) `fixtures/media/test-clip.mp4` is a 2 second H.264 + AAC clip made by `tools/media-pack/make-test-clip.ps1` with the
encoders Windows ships; `fixtures/media/README.md` says what is in it. The decoding tests run when `NV_VIDEO_PACK` names a built pack folder and are
skipped, with that reason, when it does not.

## The notices

`tools/media-pack/notices/` holds the licence and copyright texts of the 17 libraries, each copied byte for byte from a file of the library's
own source archive. The archive is the one VLC 3.0.24's build recipe names, accepted only after its SHA-512 matched the recipe's.
`tools/media-pack/video-library-notices.tsv` names each text's file in its archive and its SHA-256, and a test compares them. A library may
have more than one text (FFmpeg's licence note, LAME's explanation, libtheora's patent statement, libvpx's patent grant). The pack carries
them under `LICENSES/third-party/` and the build refuses to run, writing nothing, when one is missing or empty.

What each library's own files state (read from the archives; `video-libraries.tsv` has the same column):

- LGPL 2.1 or later: FFmpeg (its licence note adds MIT/BSD-style files and three files from the IJG's libjpeg, for which the pack's
  `NOTICE.txt` carries the credit it asks for), libebml, libmatroska, libdvbpsi.
- BSD (2 or 3 clause): OpenJPEG, dav1d (2 clause); libogg, libvorbis, Opus, FLAC (the libFLAC text), libtheora, libvpx, SpeexDSP (3 clause).
- **Not in that group:** LAME (LGPL, version 2 or later: "GNU Library General Public License"), mpg123 (LGPL version 2.1 only), libgsm (a permissive
  notice of the Technische Universitaet Berlin), zlib (the zlib licence).

Two of these licence texts ask for an acknowledgement, and the pack's `NOTICE.txt` carries both: FFmpeg's asks for the credit to the Independent JPEG
Group, and LAME's own licence file asks users to acknowledge that LAME is used and to link to its web site (it names www.mp3dev.org, which is the
address `NOTICE.txt` gives). The build script writes these lines from the library list, and `-Verify` refuses a pack whose `NOTICE.txt` lacks one.

- **The notice texts.** (Done: the texts are in place, as "The notices" says above. The words "holds none yet" below described the folder before they were added; the rule still holds.) `tools/media-pack/notices/` holds none yet, so the build refuses to make a pack: the licence and copyright text of
  each library in `video-libraries.tsv` has to come from that library's own source (the addresses and hashes are in the list), not from
  another version of it or from memory. A library with no text there stops the build; nothing is shipped without it.

## What is not here yet

- **Whether the Windows release was built from exactly the versions the recipes name.** The texts are those of the source archives of the recipe's
  versions; the shipped binaries carry no version strings that settle it.
- **A TLS plugin in the pack.** The TLS plugin and the https access plugin are left out on purpose: https is fetched by the helper itself (next section), so the pack needs neither; the section after it records what the TLS plugin would have held.

## https: fetched by the helper, not by the engine

The engine in the pack speaks plain http only, to a gate inside the helper (`SiteGate`) on the loopback address. For an https address the helper gives the
engine plain http with the suffix `.https.invalid` after the host name (the top-level name `.invalid` is reserved and never resolves); the gate takes the
suffix off and fetches the real https address itself with the platform's own TLS (`System.Net.Security.SslStream`: the operating system's trust store,
the certificate's dates and the host name; the validation callback only notes what the platform found and answers no to any failure). A certificate that fails is refused before any byte of the request is sent and the
person is told in plain words; there is no setting that accepts it anyway (a Debug build of the helper, used by tests, can trust one extra named root; a Release build cannot). Revocation lists are not looked up (that would be a request to the
certificate authority). A redirect to an https address of an allowed site is rewritten to come back through the gate; a redirect to another site stops and
asks, as for http; a redirect from https down to plain http on the same site is refused. What it does not cover: streams and playlists that fetch their
own segments (HLS, DASH; the pack holds no reader for them), an https address with an IPv6 host, and https written with port 80. A site that has been fetched over https is not fetched over plain http afterwards by the same gate, so a redirect chain or a playlist entry cannot step down.

## https: what the TLS plugin holds and what its libraries' files say (not shipped)

`plugins/misc/libgnutls_plugin.dll` holds GnuTLS 3.8.13, nettle 3.10.2, GMP 6.3.0 and libtasn1 4.21.0 inside itself (VLC's build recipe builds GnuTLS
with its own libtasn1 and unistring code and without its tools, and builds nettle against GMP). `plugins/access/libhttps_plugin.dll` needs it. What
the libraries' own files state (the versions of VLC 3.0.24's recipes, read from their source archives):

- GnuTLS: the main libraries are LGPL 2.1 or later; the tools and tests are GPL 3 or later. Its README adds that nettle and GMP are dual licensed
  (LGPL 3 or later, or GPL 2 or later) and that binaries linking them must adhere to either the LGPL 3 or later or the GPL 2 or later.
- nettle and GMP: each source file says it may be used under the LGPL 3 or later, or the GPL 2 or later, "or both in parallel".
- libtasn1: the library is LGPL 2.1 or later; the tools and tests are GPL 3 or later.
- VLC: the plugin file states the LGPL 2.1 or later (VLC's own `modules/misc/gnutls.c` says the same). VLC 3.0.24's `NEWS` only lists version updates of
  GnuTLS, nettle and GMP; neither it nor `COPYING` says what terms the plugin as a whole is distributed under.

The plugin is therefore not in the pack. Whether the pack may carry it, and under which terms, is a decision for the project's owner.

## Addresses on your own network

The same switch and the same check cover parcel music. An address written as numbers, or localhost, is refused before the question about its site; any other name is looked up only after you have allowed its site, and refused then if it leads to your own network. Turning the switch off stops a video or parcel music that is coming from your own network; one that started there and is now coming from a public address plays on.

A video address that leads to your own network is refused unless **Preferences > Sound > More > Allow media from my own network** is ticked (off by default). That covers
loopback (127.0.0.0/8, ::1), private ranges (10/8, 172.16/12, 192.168/16, fc00::/7), link-local (169.254/16, fe80::/10), carrier-grade shared space (100.64/10), the unspecified
address, multicast and the reserved ranges, and an IPv6 address that carries one of these (IPv4-mapped, 64:ff9b::/96, 2002::/16). The gate looks a host name up once for each
request, checks every address the answer holds, and connects only to those addresses, so a name that answers differently the next time, or answers with a public and a local
address together, gets nothing. An address written as numbers is refused before the site question; a redirect to one is not passed on; a name that resolves to one is refused
when its request is made. Nothing is requested from the address, and the person gets a plain message. With the setting on, such an address is treated like any other: the site
question comes first, and the video plays once the site is allowed. The setting reaches the running helper at once (the `local 1` and `local 0` lines of the helper's input).
