# Copyright (c) 2026 Legion Builds
# SPDX-License-Identifier: LGPL-2.1-or-later

# =====================================================================================
# login-retry.ps1 - dot-sourced by the live check and the live driver. A region goes on counting a viewer that ended without
# logging out until it times it out, and refuses the account's next login until then. A login refused for that is waited out and
# tried once more. The wait is 90 s (NV_LOGIN_RETRY_SECONDS). Only the viewer is asked anything.
# =====================================================================================

# the viewer's session state after a refusal for a session the grid still holds: idle, no session, and the grid's own words
function Test-RefusedAsOnline($State) {
    return [bool]($State -and -not $State.busy -and (-not $State.has_session -or $State.ended) -and ([string]$State.status) -match 'presence|already logged in')
}

# Runs $Login, watches $State (up to $Seconds) for how it went, and after such a refusal waits and runs $Login once more.
# Returns the reply of the last login.
function Invoke-LoginWithRetry([scriptblock]$Login, [scriptblock]$State, [int]$Seconds = 150) {
    $reply = & $Login
    $wait = 90
    if ($env:NV_LOGIN_RETRY_SECONDS -match '^\d{1,4}$') { $wait = [int]$env:NV_LOGIN_RETRY_SECONDS }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 500
        $s = & $State
        if (-not $s) { continue }
        if (Test-RefusedAsOnline $s) {
            [Console]::Out.WriteLine("login refused: the account is still counted online; waiting $wait s, then trying once more")
            Start-Sleep -Seconds $wait
            return (& $Login)
        }
        if ($s.stage -eq "InWorld") { break }
        # not under way and no refusal of that kind: given a few seconds to begin, it has failed for another reason
        if (-not $s.busy -and (-not $s.has_session -or $s.ended) -and $clock.Elapsed.TotalSeconds -ge 3) { break }
    }
    return $reply
}
