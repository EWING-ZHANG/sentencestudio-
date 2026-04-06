Get-Process dotnet -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$pgHome='C:\Users\ak71z\pgsql17-bin\pgsql'
$data='C:\Users\ak71z\pgsql17-data'
& "$pgHome\bin\pg_ctl.exe" -D $data stop | Out-Null
