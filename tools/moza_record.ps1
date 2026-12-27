# Record wheel input changes from group 0x44 and group them into numbered "actions".
# Usage: .\moza_record.ps1 -Seconds 180 [-Gap 600] [-Out record.csv]
param(
  [string]$Port = 'COM5',
  [int]$Seconds = 180,
  [int]$Gap = 600,          # ms of quiet that separates two actions
  [string]$Out = ''
)
$momentary = 12..17        # button bitmask bytes
$pulseByte = 19            # encoder step pulses (bit 0 is always set)
$ignore = @(25)            # check byte

function New-Frame([byte]$grp, [byte]$dev) {
  $f = [byte[]](0x7E, 0x00, $grp, $dev, 0)
  $sum = 0x0D; for ($i = 0; $i -lt 4; $i++) { $sum += $f[$i] }; $f[4] = [byte]($sum -band 0xFF); return ,$f
}
$req = New-Frame 0x44 0x17

$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true; $sp.Open()
$buf = [System.Collections.Generic.List[byte]]::new()

function Get-State {
  $sp.Write($req, 0, $req.Length)
  $sw = [Diagnostics.Stopwatch]::StartNew()
  while ($sw.ElapsedMilliseconds -lt 40) {
    while ($sp.BytesToRead -gt 0) { $buf.Add([byte]$sp.ReadByte()) }
    while ($buf.Count -ge 2) {
      if ($buf[0] -ne 0x7E) { $buf.RemoveAt(0); continue }
      $len = $buf[1] + 5
      if ($buf.Count -lt $len) { break }
      $fr = $buf.GetRange(0, $len).ToArray()
      $sum = 0x0D; for ($i = 0; $i -lt $len - 1; $i++) { $sum += $fr[$i] }
      if (($sum -band 0xFF) -ne $fr[$len - 1]) { $buf.RemoveAt(0); continue }
      $buf.RemoveRange(0, $len)
      if ($fr[2] -eq 0xC4 -and $fr[3] -eq 0x71 -and $len -eq 31) { return ,$fr[4..29] }
    }
  }
  return $null
}

$events = [System.Collections.ArrayList]::new()
$prev = $null; $polls = 0; $misses = 0
$t0 = [Diagnostics.Stopwatch]::StartNew()
try {
  while ($t0.Elapsed.TotalSeconds -lt $Seconds) {
    $s = Get-State; $polls++
    if (-not $s) { $misses++; continue }
    if ($prev) {
      $ms = [int]$t0.ElapsedMilliseconds
      for ($b = 0; $b -lt 26; $b++) {
        if ($ignore -contains $b -or $s[$b] -eq $prev[$b]) { continue }
        if ($momentary -contains $b -or $b -eq $pulseByte) {
          $diff = $s[$b] -bxor $prev[$b]
          for ($bit = 0; $bit -lt 8; $bit++) {
            if ($diff -band (1 -shl $bit)) {
              $on = [bool]($s[$b] -band (1 -shl $bit))
              [void]$events.Add([pscustomobject]@{ Ms = $ms; Kind = $(if ($b -eq $pulseByte) { 'pulse' } else { 'button' }); Id = "b$b.$bit"; Change = $(if ($on) { 'down' } else { 'up' }) })
            }
          }
        } else {
          [void]$events.Add([pscustomobject]@{ Ms = $ms; Kind = 'value'; Id = "b$b"; Change = ('{0:X2}->{1:X2}' -f $prev[$b], $s[$b]) })
        }
      }
    } else { "initial state: " + (($s | ForEach-Object { $_.ToString('X2') }) -join ' ') }
    $prev = $s
  }
} finally { $sp.Close() }

"polls: $polls ($([math]::Round($polls / $Seconds)) per second), missed replies: $misses"
# group events into actions separated by quiet gaps
$action = 0; $lastMs = -100000; $acts = @{}
foreach ($e in $events) {
  if ($e.Ms - $lastMs -gt $Gap) { $action++ }
  $lastMs = $e.Ms
  $e | Add-Member -NotePropertyName Action -NotePropertyValue $action
  if (-not $acts.ContainsKey($action)) { $acts[$action] = [System.Collections.ArrayList]::new() }
  [void]$acts[$action].Add($e)
}
"actions detected: $action"
for ($a = 1; $a -le $action; $a++) {
  $list = $acts[$a]
  $btn = ($list | Where-Object { $_.Kind -eq 'button' -and $_.Change -eq 'down' } | ForEach-Object Id | Select-Object -Unique) -join ','
  $pul = ($list | Where-Object { $_.Kind -eq 'pulse' -and $_.Change -eq 'down' } | Group-Object Id | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ','
  $val = ($list | Where-Object Kind -eq 'value' | ForEach-Object { "$($_.Id) $($_.Change)" }) -join ', '
  $parts = @(); if ($btn) { $parts += "buttons: $btn" }; if ($pul) { $parts += "encoder pulses: $pul" }; if ($val) { $parts += "values: $val" }
  "#{0,-3} at {1,6:N1}s  {2}" -f $a, ($list[0].Ms / 1000), ($parts -join '  |  ')
}
if ($Out) { $events | Export-Csv -NoTypeInformation -Path $Out; "saved $Out" }
