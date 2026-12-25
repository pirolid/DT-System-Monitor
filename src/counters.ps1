$cpuName=$null
$gpuNames=@()
try { $cpuName=(Get-CimInstance Win32_Processor -ErrorAction Stop | Select-Object -First 1 -ExpandProperty Name) } catch { [Console]::Error.WriteLine($_.Exception.Message) }
try { $gpuNames=@(Get-CimInstance Win32_VideoController -ErrorAction Stop | Where-Object { $_.Name } | Select-Object -ExpandProperty Name) } catch { [Console]::Error.WriteLine($_.Exception.Message) }
@{cpuName=$cpuName;gpuNames=$gpuNames} | ConvertTo-Json -Compress -Depth 4
