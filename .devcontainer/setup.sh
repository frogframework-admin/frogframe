#!/usr/bin/env bash
set -euo pipefail

if [ ! -f .env ]; then
    cp .env.example .env
    chmod 600 .env
    echo "Created .env from .env.example"
fi

dotnet restore
dotnet publish src/Apps.Erp/Apps.Erp.csproj -c Release -o ./publish --no-restore
