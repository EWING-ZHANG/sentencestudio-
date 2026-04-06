param(
    [ValidateSet('openai', 'codex')]
    [string]$AiProvider = 'codex'
)

& 'C:\Users\ak71z\SentenceStudio\start-postgres.ps1'
Start-Sleep -Seconds 3
Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','C:\Users\ak71z\SentenceStudio\start-api.ps1','-AiProvider',$AiProvider -RedirectStandardOutput 'C:\Users\ak71z\SentenceStudio\api-run.log' -RedirectStandardError 'C:\Users\ak71z\SentenceStudio\api-run.err.log' -WindowStyle Hidden | Out-Null
Start-Sleep -Seconds 5
Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','C:\Users\ak71z\SentenceStudio\start-webapp.ps1','-AiProvider',$AiProvider -RedirectStandardOutput 'C:\Users\ak71z\SentenceStudio\webapp-run.log' -RedirectStandardError 'C:\Users\ak71z\SentenceStudio\webapp-run.err.log' -WindowStyle Hidden | Out-Null



