#!/usr/bin/env bash
# Publica la API en /opt/astrion/api desde lo que haya en `main`.
#   ssh root@servidor 'bash -s' < deploy/deploy.sh
#
# La configuracion real NO se toca aqui: vive en
# /opt/astrion/api/appsettings.Production.json y sobrevive a los redespliegues.
set -euo pipefail
RAIZ=/home/astrion/mex-orbit-v1
cd "$RAIZ/mex-orbit-api"
git fetch -q origin main && git reset -q --hard origin/main
echo "api commit: $(git log --oneline -1)"
dotnet publish src/MexOrbit.Api/MexOrbit.Api.csproj -c Release -o /opt/astrion/api --nologo -v q
systemctl restart astrion-api.service
sleep 3
systemctl is-active --quiet astrion-api.service || { journalctl -u astrion-api -n 30 --no-pager; exit 1; }
curl -fsS http://127.0.0.1:5110/v1/health && echo && echo "API OK"
