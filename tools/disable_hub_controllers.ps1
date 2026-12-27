# Disable the MOZA Universal Hub's game-controller interfaces (they send ghost input). Keeps the COM port enabled.
$targets = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match '^USB\\VID_346E&PID_0020&MI_0[1-9]' -and $_.Class -eq 'HIDClass' }
if (-not $targets) { 'No enabled Universal Hub controller interfaces found.'; return }
foreach ($d in $targets) {
  $out = & pnputil.exe /disable-device $d.InstanceId 2>&1 | Out-String
  if ($out -match 'reboot') { "Disabled (restart needed): $($d.InstanceId)" }
  elseif ($LASTEXITCODE -eq 0) { "Disabled: $($d.InstanceId)" }
  else { "FAILED: $($d.InstanceId)`n$out" }
}