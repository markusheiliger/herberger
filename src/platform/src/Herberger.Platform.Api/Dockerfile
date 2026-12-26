# Herberger Platform image (research R1, R10). Build from the repository root:
#   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform .
# The default command serves the Platform; `initialize` runs the one-shot initialization.

FROM node:22-bookworm-slim AS ui
WORKDIR /repo/src/platform/src/Herberger.Platform.ManagementUi
COPY src/platform/src/Herberger.Platform.ManagementUi/package.json src/platform/src/Herberger.Platform.ManagementUi/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/platform/src/Herberger.Platform.ManagementUi/ ./
# Vite writes the production build into the Api's static web root.
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/platform/src/ src/platform/src/
COPY src/shared/platform-api/*.yaml src/shared/platform-api/
COPY --from=ui /repo/src/platform/src/Herberger.Platform.Api/wwwroot/ src/platform/src/Herberger.Platform.Api/wwwroot/
RUN dotnet publish src/platform/src/Herberger.Platform.Api/Herberger.Platform.Api.csproj \
    --configuration Release --output /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# ffprobe and FFmpeg inspect and prepare media; curl serves the container health check.
RUN apt-get update \
    && apt-get install --yes --no-install-recommends ffmpeg curl \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -o app -g app -m 0750 /var/lib/herberger-init
WORKDIR /app
COPY --from=api /app/ ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
# 8443 serves HTTPS; 8080 serves HTTP only behind a trusted reverse proxy.
EXPOSE 8443 8080
USER app
ENTRYPOINT ["dotnet", "Herberger.Platform.Api.dll"]
