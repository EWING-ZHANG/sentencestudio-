param(
    [ValidateSet('openai', 'codex')]
    [string]$AiProvider = 'codex'
)

$env:ASPNETCORE_ENVIRONMENT='Development'
$env:ASPNETCORE_URLS='http://localhost:5172'
$env:AI__Selected = if ($AiProvider -eq 'codex') { 'fallback' } else { 'primary' }
$env:AI__Primary__Provider='openai'
$env:AI__Primary__Model='gpt-4o-mini'
if ([string]::IsNullOrWhiteSpace($env:AI__Primary__ApiKey)) {
    $env:AI__Primary__ApiKey='not-configured'
}
$env:AI__Fallback__Provider='codex'
$env:AI__Fallback__Model='gpt-5.3-codex'
if (-not $env:AI__Fallback__ApiKey) {
    $env:AI__Fallback__ApiKey=''
}
$env:ElevenLabsKey='sk_be9228bb17866098226955b2db03a4c56e20c06ea31a2dfc'
$env:ApiBaseUrl='http://localhost:5081'
$env:ConnectionStrings__sentencestudio='Host=localhost;Port=5432;Database=sentencestudio;Username=postgres;Password=SentenceStudioPg2026!;SSL Mode=Disable;Trust Server Certificate=true'
& 'C:\Users\ak71z\.dotnet\dotnet.exe' 'C:\Users\ak71z\SentenceStudio\src\SentenceStudio.WebApp\bin\Release\net10.0\SentenceStudio.WebApp.dll'



