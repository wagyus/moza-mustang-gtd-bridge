# Send one or more MOZA requests through the hub's serial port and print matching replies.
# Each request is "GRP DEV PAYLOAD..." in hex, e.g. "1E 12 39 00 00 00 00 00 00 01".
# Usage: .\moza_send.ps1 -Req "1E 12 39 00 00 00 00 00 00 01","64 12 02 00 01" [-Repeat 20] [-Wait 150]
param(
  [string]$Port = 'COM5',
  [Parameter(Mandatory)][string[]]$Req,
  [int]$Repeat = 1,
  [int]$Wait = 150,
  [switch]$ChangesOnly
)

function Hex([byte[]]$b) { ($b | ForEach-Object { $_.ToString('X2') }) -join ' ' }
function New-Frame([byte]$grp, [byte]$dev, [byte[]]$payload) {
  $f = [System.Collections.Generic.List[byte]]::new()
  $f.Add(0x7E); $f.Add([byte]$payload.Length); $f.Add($grp); $f.Add($dev); if ($payload.Length) { $f.AddRange($payload) }
  $sum = 0x0D; foreach ($b in $f) { $sum += $b }
  $f.Add([byte]($sum -band 0xFF)); return ,$f.ToArray()
}
function Swap([byte]$d) { [byte]((($d -band 0x0F) -shl 4) -bor (($d -shr 4) -band 0x0F)) }

$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true
$sp.Open()
$buf = [System.Collections.Generic.List[byte]]::new()
function Read-Frames([int]$ms) {
  $frames = @(); $end = (Get-Date).AddMilliseconds($ms)
  while ((Get-Date) -lt $end) {
    while ($sp.BytesToRead -gt 0) { $buf.Add([byte]$sp.ReadByte()) }
    while ($buf.Count -ge 2) {
      if ($buf[0] -ne 0x7E) { $buf.RemoveAt(0); continue }
      $len = $buf[1] + 5
      if ($buf.Count -lt $len) { break }
      $fr = $buf.GetRange(0, $len).ToArray()
      $sum = 0x0D; for ($i = 0; $i -lt $len - 1; $i++) { $sum += $fr[$i] }
      if (($sum -band 0xFF) -eq $fr[$len - 1]) { $frames += ,$fr; $buf.RemoveRange(0, $len) } else { $buf.RemoveAt(0) }
    }
    Start-Sleep -Milliseconds 2
  }
  return ,$frames
}

$reqs = foreach ($r in $Req) {
  $b = [byte[]]($r.Trim() -split '\s+' | ForEach-Object { [Convert]::ToByte($_, 16) })
  [pscustomobject]@{ Text = $r; Grp = $b[0]; Dev = $b[1]; Frame = (New-Frame $b[0] $b[1] ([byte[]]$b[2..($b.Length - 1)] | Where-Object { $true })) }
}
# fix: payload when only grp+dev given
foreach ($q in $reqs) { if (($q.Text.Trim() -split '\s+').Count -eq 2) { $q.Frame = New-Frame $q.Grp $q.Dev ([byte[]]@()) } }

try {
  [void](Read-Frames 300)
  $prev = @{}; $t0 = Get-Date
  for ($n = 0; $n -lt $Repeat; $n++) {
    foreach ($q in $reqs) {
      $sp.Write($q.Frame, 0, $q.Frame.Length)
      $replies = [System.Collections.ArrayList]::new(); $other = [System.Collections.ArrayList]::new()
      foreach ($fr in (Read-Frames $Wait)) {
        if ($fr[2] -eq ($q.Grp -bor 0x80) -and $fr[3] -eq (Swap $q.Dev)) {
          [void]$replies.Add($(if ($fr.Length -gt 5) { Hex $fr[4..($fr.Length - 2)] } else { '(empty)' }))
        } elseif (-not ($fr[2] -eq 0xC3 -and $fr[4] -eq 0x7C) -and -not ($fr[2] -eq 0x0E -and $fr[3] -eq 0x21) -and -not ($fr[2] -eq 0x0E -and $fr[4] -eq 0x05)) {
          $body = ''
          if ($fr.Length -gt 5) { $body = [string](Hex $fr[4..($fr.Length - 2)]) }
          [void]$other.Add($fr[2].ToString('X2') + '/' + $fr[3].ToString('X2') + ': ' + $body)
        }
      }
      $txt = if ($replies.Count) { $replies -join ' || ' } else { '(no reply)' }
      if ($other.Count) { $txt += '   [other: ' + ($other -join ' | ') + ']' }
      if ($ChangesOnly -and $prev[$q.Text] -eq $txt) { continue }
      $prev[$q.Text] = $txt
      if ($Repeat -eq 1 -or $n -eq 0 -or $ChangesOnly) { $sent = Hex $q.Frame } else { $sent = '' }
      "{0,6:N2}s  REQ [{1}]  ->  {2}" -f ((Get-Date) - $t0).TotalSeconds, $q.Text, $txt
    }
  }
} finally { $sp.Close() }
