$raw = [Console]::In.ReadToEnd()
$name = 'world'
if ($raw -match '"name"\s*:\s*"([^"]+)"') { $name = $Matches[1] }
Write-Output "Hello, $name! (from the hello plugin)"
