# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later
<#
.SYNOPSIS
  Makes the small H.264 + AAC test clip (an .mp4) with the encoders Windows itself ships (Media Foundation).

.DESCRIPTION
  The clip is generated content, not a recording: 50 frames of 320 x 240 at 25 frames per second (2 seconds), and a 440 Hz sine tone
  (mono, 44100 Hz, peak 16000 of 32767). Nothing is downloaded and no third-party encoder is used: the video goes through the
  Windows H.264 encoder (mfh264enc.dll, Baseline profile) and the audio through the Windows AAC encoder (mfaacenc.dll), both written
  into an MP4 file by the Media Foundation sink writer.

  Picture, so a test can check what it decoded (pixel x, y counted from the top left of the picture):
    top-left quadrant     solid red    (220, 30, 30)
    top-right quadrant    solid green  (30, 200, 30)
    bottom-left quadrant  solid blue   (30, 30, 220)
    bottom-right quadrant solid yellow (230, 220, 30)
  and a white 16 x 16 square on the horizontal middle band (y 112 to 127) that moves 6 pixels to the right on every frame
  (x = 6 * frame number, frames numbered from 0), so no two frames are alike. The quadrant colours are lossy after encoding (the
  encoder keeps one colour value per 2 x 2 pixels and rounds), so a check needs a tolerance.

  Windows without the H.264 or AAC Media Foundation encoder cannot make the clip: the script says so and exits 3.
  An -Out file that already exists is refused (exit 2): nothing is overwritten or deleted.

  Exit codes: 0 done; 2 -Out already exists or its folder is missing; 3 no Windows H.264 or AAC encoder; 1 any other error; 64 wrong use.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\media-pack\make-test-clip.ps1 -Out <new folder>\test-clip.mp4
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Out
)

$ErrorActionPreference = 'Stop'
if (-not [System.IO.Path]::IsPathRooted($Out)) { [Console]::Error.WriteLine('Give -Out as an absolute path.'); exit 64 }
if (Test-Path -LiteralPath $Out) { [Console]::Error.WriteLine("Refusing to overwrite $Out"); exit 2 }
if (-not (Test-Path -LiteralPath (Split-Path -Parent $Out) -PathType Container)) { [Console]::Error.WriteLine('The folder of -Out does not exist.'); exit 2 }

$system = [Environment]::GetFolderPath('System')
foreach ($encoder in 'mfh264enc.dll', 'mfaacenc.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $system $encoder))) {
        [Console]::Error.WriteLine("This Windows has no $encoder (the Media Foundation H.264 or AAC encoder); the clip cannot be made here.")
        exit 3
    }
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class TestClipMaker
{
    const int Width = 320, Height = 240, Fps = 25, Frames = 50, Rate = 44100, Chunk = 1024;
    static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid SubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    static readonly Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    static readonly Guid PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    static readonly Guid InterlaceMode = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    static readonly Guid DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    static readonly Guid Mpeg2Profile = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036");
    static readonly Guid AudioChannels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid AudioRate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid AudioBits = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid AudioBytesPerSecond = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    static readonly Guid AudioBlockAlign = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
    static readonly Guid AacPayload = new Guid("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    static readonly Guid AacLevel = new Guid("7632f0e6-9538-4d61-acda-ea29c8c14456");
    static readonly Guid HardwareTransforms = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
    static readonly Guid VideoType = new Guid("73646976-0000-0010-8000-00aa00389b71");
    static readonly Guid AudioType = new Guid("73647561-0000-0010-8000-00aa00389b71");
    static readonly Guid H264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
    static readonly Guid Rgb32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
    static readonly Guid Aac = new Guid("00001610-0000-0010-8000-00aa00389b71");
    static readonly Guid Pcm = new Guid("00000001-0000-0010-8000-00aa00389b71");

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFAttributes
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble();
        void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob();
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
        void SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, ulong value);
        void SetDouble();
        void SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPStruct)] Guid value);
        void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex();
        void CopyAllItems();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaType
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble();
        void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob();
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
        void SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, ulong value);
        void SetDouble();
        void SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPStruct)] Guid value);
        void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex();
        void CopyAllItems();
        void GetMajorType(); void IsCompressedFormat(); void IsEqual(); void GetRepresentation(); void FreeRepresentation();
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSample
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble();
        void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob();
        void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems(); void SetUINT32();
        void SetUINT64(); void SetDouble(); void SetGUID(); void SetString(); void SetBlob(); void SetUnknown(); void LockStore();
        void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
        void SetSampleTime(long time);
        void GetSampleDuration();
        void SetSampleDuration(long duration);
        void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
        void AddBuffer(IMFMediaBuffer buffer);
        void RemoveBufferByIndex(); void RemoveAllBuffers(); void GetTotalLength(); void CopyToBuffer();
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaBuffer
    {
        void Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        void Unlock();
        void GetCurrentLength();
        void SetCurrentLength(int length);
        void GetMaxLength();
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSinkWriter
    {
        void AddStream(IMFMediaType type, out int streamIndex);
        void SetInputMediaType(int streamIndex, IMFMediaType type, IMFAttributes encodingParameters);
        void BeginWriting();
        void WriteSample(int streamIndex, IMFSample sample);
        void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        void Finalize_();
        void GetServiceForStream(); void GetStatistics();
    }

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IMFAttributes attributes, int size);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IMFSample sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IMFAttributes attributes, out IMFSinkWriter writer);

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException(what + " failed, HRESULT 0x" + hr.ToString("x8"));
    }

    static ulong Pack(int high, int low) { return ((ulong)(uint)high << 32) | (uint)low; }

    static void Fill(byte[] pixels, int frame)
    {
        // RGB32 as the sink writer takes it: B, G, R, X per pixel, top row first.
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                byte r, g, b;
                if (y < Height / 2) { if (x < Width / 2) { r = 220; g = 30; b = 30; } else { r = 30; g = 200; b = 30; } }
                else { if (x < Width / 2) { r = 30; g = 30; b = 220; } else { r = 230; g = 220; b = 30; } }
                int left = 6 * frame;
                if (y >= 112 && y < 128 && x >= left && x < left + 16) { r = 255; g = 255; b = 255; }
                int i = (y * Width + x) * 4;
                pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; pixels[i + 3] = 255;
            }
    }

    static IMFSample MakeSample(byte[] data, int length, long time, long duration)
    {
        IMFMediaBuffer buffer; Check(MFCreateMemoryBuffer(length, out buffer), "MFCreateMemoryBuffer");
        IntPtr target; int max, current;
        buffer.Lock(out target, out max, out current);
        Marshal.Copy(data, 0, target, length);
        buffer.Unlock();
        buffer.SetCurrentLength(length);
        IMFSample sample; Check(MFCreateSample(out sample), "MFCreateSample");
        sample.AddBuffer(buffer);
        sample.SetSampleTime(time);
        sample.SetSampleDuration(duration);
        return sample;
    }

    public static void Make(string path)
    {
        Check(MFStartup(0x00020070, 0), "MFStartup");
        try
        {
            IMFAttributes settings; Check(MFCreateAttributes(out settings, 1), "MFCreateAttributes");
            settings.SetUINT32(HardwareTransforms, 0); // software encoders only, so the result does not depend on the graphics card
            IMFSinkWriter writer; Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, settings, out writer), "MFCreateSinkWriterFromURL");

            IMFMediaType videoOut; Check(MFCreateMediaType(out videoOut), "MFCreateMediaType");
            videoOut.SetGUID(MajorType, VideoType); videoOut.SetGUID(SubType, H264);
            videoOut.SetUINT32(AvgBitrate, 800000); videoOut.SetUINT32(InterlaceMode, 2);
            videoOut.SetUINT64(FrameSize, Pack(Width, Height)); videoOut.SetUINT64(FrameRate, Pack(Fps, 1));
            videoOut.SetUINT64(PixelAspect, Pack(1, 1)); videoOut.SetUINT32(Mpeg2Profile, 66);
            int video; writer.AddStream(videoOut, out video);

            IMFMediaType audioOut; Check(MFCreateMediaType(out audioOut), "MFCreateMediaType");
            audioOut.SetGUID(MajorType, AudioType); audioOut.SetGUID(SubType, Aac);
            audioOut.SetUINT32(AudioBits, 16); audioOut.SetUINT32(AudioRate, Rate); audioOut.SetUINT32(AudioChannels, 1);
            audioOut.SetUINT32(AudioBytesPerSecond, 16000); audioOut.SetUINT32(AudioBlockAlign, 1);
            audioOut.SetUINT32(AacPayload, 0); audioOut.SetUINT32(AacLevel, 0x29);
            int audio; writer.AddStream(audioOut, out audio);

            IMFMediaType videoIn; Check(MFCreateMediaType(out videoIn), "MFCreateMediaType");
            videoIn.SetGUID(MajorType, VideoType); videoIn.SetGUID(SubType, Rgb32);
            videoIn.SetUINT32(InterlaceMode, 2); videoIn.SetUINT64(FrameSize, Pack(Width, Height));
            videoIn.SetUINT64(FrameRate, Pack(Fps, 1)); videoIn.SetUINT64(PixelAspect, Pack(1, 1));
            videoIn.SetUINT32(DefaultStride, (uint)(Width * 4)); // positive stride: the top row comes first
            writer.SetInputMediaType(video, videoIn, null);

            IMFMediaType audioIn; Check(MFCreateMediaType(out audioIn), "MFCreateMediaType");
            audioIn.SetGUID(MajorType, AudioType); audioIn.SetGUID(SubType, Pcm);
            audioIn.SetUINT32(AudioBits, 16); audioIn.SetUINT32(AudioRate, Rate); audioIn.SetUINT32(AudioChannels, 1);
            audioIn.SetUINT32(AudioBytesPerSecond, Rate * 2); audioIn.SetUINT32(AudioBlockAlign, 2);
            writer.SetInputMediaType(audio, audioIn, null);

            writer.BeginWriting();
            byte[] pixels = new byte[Width * Height * 4];
            int totalSamples = Rate * Frames / Fps, written = 0;
            byte[] pcm = new byte[Chunk * 2];
            for (int frame = 0; frame < Frames; frame++)
            {
                long time = frame * 10000000L / Fps;
                Fill(pixels, frame);
                writer.WriteSample(video, MakeSample(pixels, pixels.Length, time, 10000000L / Fps));
                // audio up to the end of this frame
                long until = (long)(frame + 1) * Rate / Fps;
                while (written < until && written < totalSamples)
                {
                    int count = (int)Math.Min(Chunk, Math.Min(until, totalSamples) - written);
                    for (int i = 0; i < count; i++)
                    {
                        short value = (short)Math.Round(16000.0 * Math.Sin(2.0 * Math.PI * 440.0 * (written + i) / Rate));
                        pcm[2 * i] = (byte)(value & 0xff); pcm[2 * i + 1] = (byte)((value >> 8) & 0xff);
                    }
                    writer.WriteSample(audio, MakeSample(pcm, count * 2, written * 10000000L / Rate, count * 10000000L / Rate));
                    written += count;
                }
            }
            writer.Finalize_();
        }
        finally { MFShutdown(); }
    }
}
'@

try {
    [TestClipMaker]::Make($Out)
}
catch {
    if (Test-Path -LiteralPath $Out) { Write-Warning "A partial file was left at $Out; move it aside before trying again." }
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
$file = Get-Item -LiteralPath $Out
$hash = (Get-FileHash -LiteralPath $Out -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output ("wrote {0} bytes, sha256 {1}" -f $file.Length, $hash)
exit 0
