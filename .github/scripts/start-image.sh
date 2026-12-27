#!/bin/bash
# Starts the panel's image as docker-compose.yml does (read-only, no extra rights, a new data volume) and waits up to a minute
# for its health check to pass. Used by checks.yml and by release.yml before it pushes the image:
#   bash .github/scripts/start-image.sh gmm-webpanel:check
set -euo pipefail

docker run -d --name panel-check --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges:true \
  -v panel-check:/data "$1" > /dev/null
trap 'docker rm -f panel-check > /dev/null; docker volume rm panel-check > /dev/null' EXIT

# The image's own check: "gmmpanel health" asks /healthz, which writes to the data folder and reads the database
for try in {1..30}; do
  if docker exec panel-check dotnet gmmpanel.dll health; then
    exit 0
  fi
  sleep 2
done
docker logs panel-check
echo "The image didn't answer /healthz." >&2
exit 1
