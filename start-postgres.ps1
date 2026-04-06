$pgHome='C:\Users\ak71z\pgsql17-bin\pgsql'
$data='C:\Users\ak71z\pgsql17-data'
$log='C:\Users\ak71z\pgsql17.log'
$env:PGPASSWORD='SentenceStudioPg2026!'

$pgIsReady = Join-Path $pgHome 'bin\pg_isready.exe'
$pgCtl = Join-Path $pgHome 'bin\pg_ctl.exe'
$psql = Join-Path $pgHome 'bin\psql.exe'
$createdb = Join-Path $pgHome 'bin\createdb.exe'

& $pgIsReady -h localhost -p 5432 -U postgres -d postgres 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    & $pgCtl -D $data -l $log -o '"-p 5432"' start | Out-Null
}

$ready = $false
for ($i = 0; $i -lt 30; $i++) {
    & $pgIsReady -h localhost -p 5432 -U postgres -d postgres 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) {
        $ready = $true
        break
    }

    Start-Sleep -Seconds 1
}

if (-not $ready) {
    throw 'PostgreSQL did not become ready on localhost:5432.'
}

$dbExists = & $psql -h localhost -p 5432 -U postgres -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname='sentencestudio'"
if (($dbExists | ForEach-Object { $_.Trim() }) -notcontains '1') {
    & $createdb -h localhost -p 5432 -U postgres sentencestudio | Out-Null
}
