#!/usr/bin/env bash
set -euo pipefail
request_file=/home/ubuntu/ewing/SentenceStudio/codex-bridge-request.json
printf '{"Prompt":"Reply with exactly OK"}' > "$request_file"
curl -fsS -H 'Content-Type: application/json' --data-binary @"$request_file" http://127.0.0.1:18787/chat
