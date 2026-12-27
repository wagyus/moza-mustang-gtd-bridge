# Read or set the Mustang GTD wheel's LED brightness (0-100). Close Pit House and the bridge first (COM5).
# Usage:
#   .\moza_brightness.ps1                    # show current values
#   .\moza_brightness.ps1 -Buttons 40        # button LEDs
#   .\moza_brightness.ps1 -Rpm 60 -Buttons 30
param([ValidateRange(0,100)][int]$Rpm = -1, [ValidateRange(0,100)][int]$Buttons = -1, [string]$Port = 'COM5')
$send = Join-Path $PSScriptRoot 'moza_send.ps1'
$req = @()
if ($Rpm -ge 0)     { $req += ('3F 17 1B 00 FF {0:X2}' -f $Rpm) }
if ($Buttons -ge 0) { $req += ('3F 17 1B 01 FF {0:X2}' -f $Buttons) }
$req += '40 17 1B 00 FF 01', '40 17 1B 01 FF 01'
$out = & $send -Port $Port -Req $req -Wait 250
foreach ($l in $out) {
  if ($l -match '40 17 1B 0([01]) FF 01\]\s+->\s+1B 0[01] FF ([0-9A-F]{2})') {
    $name = if ($Matches[1] -eq '0') { 'RPM LEDs' } else { 'Button LEDs' }
    '{0,-12} {1}' -f $name, [Convert]::ToInt32($Matches[2], 16)
  }
}
