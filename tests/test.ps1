# Tests the timer, blocking and time entry on dummy files in the temp folder.
# It never touches the real hosts file or browser policies, and needs no admin rights.
$ErrorActionPreference = 'Stop'
$t = Join-Path $env:TEMP "kanzume-test-$PID"
New-Item -ItemType Directory $t | Out-Null
$script:failed = 0
function Assert-That($name, $ok) { if ($ok) { "PASS  $name" } else { "FAIL  $name"; $script:failed++ } }
function Test-Blocked($dir) { [bool](Select-String -Path "$dir\hosts" -Pattern 'BEGIN Kanzume' -Quiet) }
function Start-Case($name, $state, $request) {
    $dir = "$t\$name"
    New-Item -ItemType Directory $dir | Out-Null
    [IO.File]::WriteAllText("$dir\hosts", "127.0.0.1 example.test`r`n")
    [IO.File]::WriteAllText("$dir\state.txt", $state)
    [IO.File]::WriteAllText("$dir\request.txt", $request)
    $env:FL_TEST_DIR = $dir
    $p = Start-Process "$t\fl.exe" /enforce -PassThru
    $null = $p.Handle
    [pscustomobject]@{ Dir = $dir; P = $p }
}
function Wait-Case($c) {
    if (-not $c.P.WaitForExit(30000)) { Stop-Process -Id $c.P.Id; return 999 }
    ($c.P.ExitTime - $c.P.StartTime).TotalSeconds
}
try {
    & "$(Split-Path $PSScriptRoot)\build.ps1" -Test -Out "$t\fl.exe"

    $env:FL_TEST_DIR = $t
    Start-Process "$t\fl.exe" "/parse `"$t\parse.txt`" `"2 hours|45 min|1h 30m|1:30|1 day|25 hours|5|abc`"" -Wait
    $got = (Get-Content "$t\parse.txt" | ForEach-Object { ($_ -split ' = ')[1] }) -join ','
    Assert-That "time entry and 24-hour limit ($got)" ($got -eq '120,45,90,90,1440,-1,0,0')

    Add-Type -Namespace FL -Name Native -MemberDefinition '[DllImport("kernel32.dll")] public static extern ulong GetTickCount64();'
    $boot = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters').BootId
    $now = [DateTime]::UtcNow
    $tick = [FL.Native]::GetTickCount64()

    # The test build counts one requested minute as one second.
    $normal = Start-Case normal '' '10'
    $tooLong = Start-Case toolong '' '1441'
    $clock = Start-Case clock "8.0;$($now.AddDays(-1).Ticks);$tick;$boot" ''
    $restart = Start-Case restart "13.0;$($now.AddSeconds(-5).Ticks);$tick;old-boot" ''
    $damaged = Start-Case damaged 'garbage' ''

    Start-Sleep 3
    Assert-That 'block turns on' (Test-Blocked $normal.Dir)
    $refused = $false
    try { [IO.File]::WriteAllText("$($normal.Dir)\hosts", '') } catch { $refused = $true }
    Assert-That 'hosts file cannot be edited during a block' $refused
    [IO.File]::WriteAllText("$($normal.Dir)\request.txt", '1')

    $n = Wait-Case $normal
    $c = Wait-Case $clock
    $r = Wait-Case $restart
    Assert-That "a shorter request is ignored and the timer ends on time ($([int]$n)s)" ($n -ge 9 -and $n -le 14)
    Assert-That 'hosts file is restored exactly' ([IO.File]::ReadAllText("$($normal.Dir)\hosts") -ceq "127.0.0.1 example.test`r`n")
    Assert-That 'a request over 24 hours is ignored' ((Wait-Case $tooLong) -lt 3 -and -not (Test-Blocked $tooLong.Dir))
    Assert-That "changing the clock does not end a block ($([int]$c)s)" ($c -ge 7 -and $c -le 12)
    Assert-That "time spent switched off counts ($([int]$r)s)" ($r -ge 6 -and $r -le 11)
    Assert-That 'a damaged timer file never leaves sites blocked' ((Wait-Case $damaged) -lt 3 -and -not (Test-Blocked $damaged.Dir))
} finally {
    Remove-Item Env:FL_TEST_DIR -ErrorAction Ignore
    Remove-Item -Recurse -Force $t
    Remove-Item -Recurse 'HKCU:\Software\KanzumeTest' -ErrorAction Ignore
}
if ($script:failed) { "$($script:failed) failed"; exit 1 }
'All tests passed.'
exit 0
