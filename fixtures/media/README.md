# Test clip for the video pack

`test-clip.mp4` is a 2 second clip with H.264 video and AAC audio. The helper's tests decode it with the video pack to show
that the pack's decoders work (`core/Viewer.Core.Tests/Media/VideoDecodingTests.cs`).

It is generated content, not a recording, and was made on Windows with the encoders Windows itself ships (Media Foundation:
`mfh264enc.dll` for H.264, Baseline profile, and `mfaacenc.dll` for AAC). No encoder was downloaded and no GPL encoder was used.
The script that makes it is `tools/media-pack/make-test-clip.ps1`:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\media-pack\make-test-clip.ps1 -Out <new file>.mp4
```

- Picture: 50 frames of 320 x 240 at 25 frames per second. Four solid quarters (top left red 220, 30, 30; top right green 30, 200, 30;
  bottom left blue 30, 30, 220; bottom right yellow 230, 220, 30) and a white 16 x 16 square on the middle band (rows 112 to 127)
  that moves 6 pixels to the right on each frame, so no two frames are alike.
- Sound: a 440 Hz sine tone, mono, 44100 Hz, peak 16000 of 32767 (level about 11314 before encoding), for the whole 2 seconds.
- Size: 37330 bytes. SHA-256 of the committed file: `483c51f8ebe95ab61b98aa3a12cda6115b96ad8502526b5c96d5169d7825c76a`.

The encoder is not bit-for-bit repeatable between Windows versions, so running the script again gives a clip that looks and sounds the
same but has another hash. The committed file stays as it is; a test checks its hash against this note.
