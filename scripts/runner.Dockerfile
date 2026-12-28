# Owner-reviewed preparation only. No host configuration, Codex auth or live integration data.
FROM node:24.24.0-bookworm-slim AS node

FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS runner
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && apt-get update \
    && apt-get install -y --no-install-recommends bubblewrap ca-certificates curl git python3 python3-venv \
    && npm install -g @openai/codex@0.180.0

ENV PLAYWRIGHT_BROWSERS_PATH=/opt/browsers NUGET_PACKAGES=/opt/nuget \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /opt/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY requirements.txt /opt/requirements.txt
RUN python3 -m venv /opt/venv \
    && /opt/venv/bin/python -m pip install -r /opt/requirements.txt \
    && /opt/venv/bin/python -m playwright install --with-deps chromium \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /tmp/restore
COPY backend/SmartDeskDashboard.Api.csproj backend/
COPY tests/SmartDeskDashboard.Api.Tests/SmartDeskDashboard.Api.Tests.csproj tests/SmartDeskDashboard.Api.Tests/
RUN dotnet restore tests/SmartDeskDashboard.Api.Tests/SmartDeskDashboard.Api.Tests.csproj \
    && dotnet restore backend/SmartDeskDashboard.Api.csproj -r linux-arm64 -p:SelfContained=true \
    && dotnet restore backend/SmartDeskDashboard.Api.csproj -r linux-arm64 -p:SelfContained=false \
    && mkdir /codex-auth && chown 1000:1000 /codex-auth \
    && rm -rf /tmp/restore
WORKDIR /work
USER 1000:1000
