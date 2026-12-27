# Send MOZA frames through the Universal Hub's serial port and print the replies.
# Usage:
#   .\moza_com.ps1 -Replay                     # replay Pit House's read of page 01 item 2C
#   .\moza_com.ps1 -Scan -Pages 0,1,2,3        # read items 00-FF on each page (group 0E -> wheel 0x17)
#   .\moza_com.ps1 -Scan -Pages 1 -Out base.csv
param(
  [string]$Port = 'COM5',
  [switch]$Replay,
  [switch]$Scan,
  [int[]]$Pages = @(0,1,2,3),
  [int]$First = 0,
  [int]$Last = 255,
  [string]$Out = '',
  [string]$WatchCsv = '',      # watch the non-0x8000 items from a scan CSV
  [int]$Seconds = 30
)

function New-Frame([byte]$grp, [byte]$dev, [byte[]]$payload) {
  $f = [System.Collections.Generic.List[byte]]::new()
  $f.Add(0x7E); $f.Add([byte]$payload.Length); $f.Add($grp); $f.Add($dev); $f.AddRange($payload)
  $sum = 0x0D; foreach ($b in $f) { $sum += $b }
  $f.Add([byte]($sum -band 0xFF)); return ,$f.ToArray()
}
function Hex([byte[]]$b) { ($b | ForEach-Object { $_.ToString('X2') }) -join ' ' }

$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true; $sp.ReadTimeout = 20
$sp.Open()
$buf = [System.Collections.Generic.List[byte]]::new()

# Read whatever arrives for $ms milliseconds; return complete, checksum-valid frames.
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

try {
  [void](Read-Frames 300)   # drain
  if ($Replay) {
    $req = New-Frame 0x0E 0x17 ([byte[]](0x00, 0x01, 0x2C))
    "SEND  $(Hex $req)"
    $sp.Write($req, 0, $req.Length)
    foreach ($fr in (Read-Frames 800)) {
      $tag = if ($fr[2] -eq 0x8E) { '  <== reply' } else { '' }
      "RECV  $(Hex $fr)$tag"
    }
  }
  if ($Scan) {
    $rows = @()
    foreach ($pg in $Pages) {
      for ($idx = $First; $idx -le $Last; $idx++) {
        # request payload as Pit House sends it: 00 <page> <item>
        $req = New-Frame 0x0E 0x17 ([byte[]]@([byte]0x00, [byte]$pg, [byte]$idx))
        $sp.Write($req, 0, $req.Length)
        $val = $null; $raw = ''
        foreach ($fr in (Read-Frames 40)) {
          if ($fr[2] -eq 0x8E -and $fr.Length -ge 8 -and $fr[5] -eq $pg -and $fr[6] -eq $idx) {
            $raw = Hex $fr[4..($fr.Length - 2)]
            # reply payload: 00 <page> <item> v3 v2 v1 v0  -> frame bytes 7..10
            if ($fr.Length -ge 12) { $val = ([int]$fr[7] -shl 24) -bor ([int]$fr[8] -shl 16) -bor ([int]$fr[9] -shl 8) -bor [int]$fr[10] }
          }
        }
        $rows += [pscustomobject]@{ Page = ('{0:X2}' -f $pg); Item = ('{0:X2}' -f $idx); Value = $val; Raw = $raw }
      }
    }
    $answered = $rows | Where-Object { $_.Raw -ne '' }
    "answered: $($answered.Count) of $($rows.Count)"
    $answered | Format-Table -AutoSize | Out-String -Width 200
    if ($Out) { $rows | Export-Csv -NoTypeInformation -Path $Out; "saved $Out" }
  }
  if ($WatchCsv) {
    $items = Import-Csv $WatchCsv | Where-Object { $_.Raw -and $_.Value -ne '32768' } |
      ForEach-Object { ,@([Convert]::ToByte($_.Page, 16), [Convert]::ToByte($_.Item, 16)) }
    "watching $($items.Count) items for ${Seconds}s - use buttons, paddles, knobs now"
    $prev = @{}; $cycles = 0; $t0 = Get-Date
    while (((Get-Date) - $t0).TotalSeconds -lt $Seconds) {
      foreach ($it in $items) { $req = New-Frame 0x0E 0x17 ([byte[]]@([byte]0, $it[0], $it[1])); $sp.Write($req, 0, $req.Length); Start-Sleep -Milliseconds 1 }
      foreach ($fr in (Read-Frames 60)) {
        if ($fr[2] -ne 0x8E -or $fr.Length -lt 12) { continue }
        $key = '{0:X2}/{1:X2}' -f $fr[5], $fr[6]
        $val = ([int]$fr[7] -shl 24) -bor ([int]$fr[8] -shl 16) -bor ([int]$fr[9] -shl 8) -bor [int]$fr[10]
        if ($prev.ContainsKey($key) -and $prev[$key] -ne $val) {
          "{0,6:N2}s  {1}  {2} -> {3}  (0x{4:X8})" -f ((Get-Date) - $t0).TotalSeconds, $key, $prev[$key], $val, $val
        }
        $prev[$key] = $val
      }
      $cycles++
    }
    "done: $cycles polling cycles, $($prev.Count) items answered"
  }
} finally { $sp.Close() }
