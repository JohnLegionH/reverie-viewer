# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# serve-test-clip.ps1 - serves the test clip (fixtures\media\test-clip.mp4) over plain http on this computer only, so that the video
# a parcel or a face names can be tried without a web server. It listens on the loopback address (127.0.0.1) and nowhere else, answers
# only GET and HEAD for /test-clip.mp4 (byte ranges too) and for /redirect.mp4, which answers 302 to the same clip under the host name
# "localhost" (another site, to try what a redirect to another site does), and every connection and request is printed and, with -Log, appended to a
# file. It stops when the window is closed or with Ctrl+C; nothing keeps it running and nothing is installed.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File <repo>\tools\media-pack\serve-test-clip.ps1 [-Port 8765] [-File <clip>] [-Log <file>]
#
# The address to give a parcel's media, or a face's media, is printed at the start: http://127.0.0.1:<port>/test-clip.mp4
# (plain http: the video pack plays no https address).
# =====================================================================================
[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)][int]$Port = 8765,
    [string]$File = "",
    [string]$Log = ""
)
$ErrorActionPreference = "Stop"
if (-not $File) { $File = Join-Path $PSScriptRoot "..\..\fixtures\media\test-clip.mp4" }
if (-not (Test-Path -LiteralPath $File -PathType Leaf)) { Write-Output "serve-test-clip: no such file: $File"; exit 3 }
$bytes = [System.IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $File).ProviderPath)
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
try { $listener.Start() } catch { Write-Output "serve-test-clip: cannot listen on 127.0.0.1:$Port ($($_.Exception.Message))"; exit 3 }
function Say([string]$line) {
    $text = "{0:HH:mm:ss.fff} {1}" -f (Get-Date), $line
    Write-Output $text
    if ($Log) { Add-Content -LiteralPath $Log -Value $text }
}
Say "listening on http://127.0.0.1:$Port/test-clip.mp4 ($($bytes.Length) bytes); Ctrl+C or closing this window stops it"
try {
    while ($true) {
        if (-not $listener.Pending()) { Start-Sleep -Milliseconds 40; continue }
        $client = $listener.AcceptTcpClient()
        try {
            $client.ReceiveTimeout = 5000
            $stream = $client.GetStream()
            $head = New-Object System.Text.StringBuilder
            $one = New-Object byte[] 1
            while (-not $head.ToString().EndsWith("`r`n`r`n") -and $head.Length -lt 8192) {
                if ($stream.Read($one, 0, 1) -eq 0) { break }
                [void]$head.Append([char]$one[0])
            }
            $lines = $head.ToString() -split "`r`n"
            $request = $lines[0]
            $hostLine = @($lines | Where-Object { $_ -match '^Host:' })[0]
            Say ("connection: " + $(if ($request) { $request } else { "(no http request: " + $head.Length + " bytes)" }) + $(if ($hostLine) { " [" + $hostLine + "]" } else { "" }))
            if ($request -match '^(GET|HEAD) /redirect\.mp4 HTTP/1\.[01]$') {
                $reply = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.0 302 Found`r`nLocation: http://localhost:$Port/test-clip.mp4`r`nConnection: close`r`nContent-Length: 0`r`n`r`n")
                $stream.Write($reply, 0, $reply.Length)
                continue
            }
            if ($request -notmatch '^(GET|HEAD) /test-clip\.mp4 HTTP/1\.[01]$') {
                $reply = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.0 404 Not Found`r`nConnection: close`r`nContent-Length: 0`r`n`r`n")
                $stream.Write($reply, 0, $reply.Length)
                continue
            }
            $from = 0; $to = $bytes.Length - 1; $ranged = $false
            foreach ($line in $lines) {
                if ($line -match '^Range: bytes=(\d+)-(\d*)$') {
                    $from = [int]$Matches[1]
                    if ($Matches[2]) { $to = [Math]::Min($to, [int]$Matches[2]) }
                    $ranged = $true
                }
            }
            if ($from -gt $to) { $from = 0; $to = $bytes.Length - 1; $ranged = $false }
            $status = if ($ranged) { "HTTP/1.0 206 Partial Content`r`nContent-Range: bytes $from-$to/$($bytes.Length)`r`n" } else { "HTTP/1.0 200 OK`r`n" }
            $header = $status + "Content-Type: video/mp4`r`nAccept-Ranges: bytes`r`nConnection: close`r`nContent-Length: $($to - $from + 1)`r`n`r`n"
            $hb = [System.Text.Encoding]::ASCII.GetBytes($header)
            $stream.Write($hb, 0, $hb.Length)
            if ($request.StartsWith("GET")) { $stream.Write($bytes, $from, $to - $from + 1) }
        } catch {
            Say ("connection ended: " + $_.Exception.GetType().Name)
        } finally {
            $client.Close()
        }
    }
} finally {
    $listener.Stop()
    Say "stopped"
}
