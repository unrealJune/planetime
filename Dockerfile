# syntax=docker/dockerfile:1

# The server with the web app in it:  docker build -t planetime .
#
# Both are built on the machine's own platform, whatever the image is for: what they make is the same
# everywhere, and only the last stage differs.

FROM --platform=$BUILDPLATFORM oven/bun:1.3.14 AS bun

FROM --platform=$BUILDPLATFORM node:26-slim AS web
COPY --from=bun /usr/local/bin/bun /usr/local/bin/bun
ENV CI=1 EXPO_NO_TELEMETRY=1
WORKDIR /src/app
COPY app/package.json app/bun.lock ./
RUN bun install --frozen-lockfile
COPY app/ ./
RUN bun run web:export

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS publish
WORKDIR /src
COPY server/NuGet.config server/Directory.Build.props server/global.json ./
COPY server/src/Planetime.Server/Planetime.Server.csproj src/Planetime.Server/
RUN dotnet restore src/Planetime.Server/Planetime.Server.csproj
COPY server/src/Planetime.Server/ src/Planetime.Server/
COPY --from=web /src/server/src/Planetime.Server/wwwroot/ src/Planetime.Server/wwwroot/
# What /healthz and the apps say this is. The release workflow sets it.
ARG VERSION=0.0.0
RUN dotnet publish src/Planetime.Server/Planetime.Server.csproj \
    --configuration Release \
    --no-restore \
    -p:UseAppHost=false \
    -p:Version=$VERSION \
    --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=publish /app/publish ./

# Cached photos and logos and the AeroAPI ledger live under /data. Nothing else is written, so the root
# filesystem can be read-only; .NET's diagnostics socket is the one thing that would want /tmp.
ENV ASPNETCORE_HTTP_PORTS=8000 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_EnableDiagnostics=0 \
    DATA_DIR=/data

USER 1000:1000
EXPOSE 8000
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "Planetime.Server.dll"]
