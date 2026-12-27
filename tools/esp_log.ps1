# Log the ESP32 sniffer's output (both cable lines at 2 Mbaud) to a file for N seconds.
# Usage: .\esp_log.ps1 -Seconds 360 -Out capture.txt [-Port COM10] [-Raw]
param([string]$Port = 'COM10', [int]$Seconds = 360, [Parameter(Mandatory)][string]$Out, [switch]$AllFrames)
$esp = New-Object System.IO.Ports.SerialPort $Port, 921600
$esp.ReadTimeout = 100; $esp.ReadBufferSize = 1MB
$esp.Open()
Start-Sleep -Milliseconds 500; [void]$esp.ReadExisting()
$esp.Write("A2000000`n"); Start-Sleep -Milliseconds 150; $esp.Write("B2000000`n"); Start-Sleep -Milliseconds 150
if ($AllFrames) { $esp.Write("d`n") }   # toggle changed-only off
$w = [System.IO.StreamWriter]::new($Out, $false)
$t0 = Get-Date
try {
  while (((Get-Date) - $t0).TotalSeconds -lt $Seconds) {
    $s = $esp.ReadExisting()
    if ($s) { $w.Write($s) } else { Start-Sleep -Milliseconds 20 }
  }
} finally {
  if ($AllFrames) { $esp.Write("d`n") }
  $w.Close(); $esp.Close()
}
"captured $((Get-Item $Out).Length) bytes to $Out"
