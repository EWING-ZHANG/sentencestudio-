#!/usr/bin/env bash
set -euo pipefail
export PATH=/home/ubuntu/.local/npm/bin:/home/ubuntu/.dotnet:$PATH
CLASH_PROXY_URL="${CLASH_PROXY_URL:-http://127.0.0.1:7890}"
NO_PROXY_LIST="${NO_PROXY_LIST:-127.0.0.1,localhost,::1}"
pkill -f SentenceStudio.WebApp.dll >/dev/null 2>&1 || true
mkdir -p /home/ubuntu/ewing/SentenceStudio
nohup env \
  YouTube__CookieFilePath=/home/ubuntu/ewing/SentenceStudio/youtube-cookies.txt \
  HTTP_PROXY="$CLASH_PROXY_URL" \
  HTTPS_PROXY="$CLASH_PROXY_URL" \
  ALL_PROXY="$CLASH_PROXY_URL" \
  NO_PROXY="$NO_PROXY_LIST" \
  http_proxy="$CLASH_PROXY_URL" \
  https_proxy="$CLASH_PROXY_URL" \
  all_proxy="$CLASH_PROXY_URL" \
  no_proxy="$NO_PROXY_LIST" \
  ASPNETCORE_ENVIRONMENT=Development \
  ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
  ASPNETCORE_URLS=http://127.0.0.1:5172 \
  AI__Selected=fallback \
  AI__Primary__Provider=openai \
  AI__Primary__Model=gpt-4o-mini \
  AI__Primary__ApiKey= \
  AI__Fallback__Provider=codex-cli \
  AI__Fallback__Model=gpt-5.2-codex \
  AI__Fallback__BaseUrl=http://127.0.0.1:18787 \
  AI__Fallback__ApiKey= \
  ElevenLabsKey=sk_be9228bb17866098226955b2db03a4c56e20c06ea31a2dfc \
  ApiBaseUrl=http://127.0.0.1:5081 \
  ConnectionStrings__sentencestudio='Host=127.0.0.1;Port=5432;Database=sentencestudio;Username=postgres;Password=SentenceStudioPg2026!;SSL Mode=Disable;Trust Server Certificate=true' \
  /home/ubuntu/.dotnet/dotnet /home/ubuntu/ewing/SentenceStudio/src/SentenceStudio.WebApp/bin/Release/net10.0/SentenceStudio.WebApp.dll \
  > /home/ubuntu/ewing/SentenceStudio/webapp-run.log 2>&1 &
echo $! > /home/ubuntu/ewing/SentenceStudio/webapp.pid
echo WEB_PID:$(cat /home/ubuntu/ewing/SentenceStudio/webapp.pid)
