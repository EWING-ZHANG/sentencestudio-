#!/usr/bin/env bash
set -euo pipefail
pkill -f "codex login --device-auth" >/dev/null 2>&1 || true
rm -f /home/ubuntu/ewing/SentenceStudio/codex-login.log /home/ubuntu/ewing/SentenceStudio/codex-login.pid
nohup /home/ubuntu/.local/npm/bin/codex login --device-auth > /home/ubuntu/ewing/SentenceStudio/codex-login.log 2>&1 < /dev/null &
echo $! > /home/ubuntu/ewing/SentenceStudio/codex-login.pid
sleep 3
cat /home/ubuntu/ewing/SentenceStudio/codex-login.log
