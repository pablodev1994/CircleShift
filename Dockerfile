# syntax=docker/dockerfile:1.7
# Staging images for CircleShift. Build from the repository root:
#   docker build --target api -t circleshift-api:<git-sha> .
#   docker build --target web -t circleshift-web:<git-sha> .
# See docs/operations/staging.md.

# ---- API -------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS api-build
WORKDIR /src
COPY global.json ./
COPY services/api/ services/api/
RUN dotnet publish services/api/src/CircleShift.Api/CircleShift.Api.csproj \
      --configuration Release --output /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS api
WORKDIR /app
COPY --from=api-build /out ./
ENV ASPNETCORE_ENVIRONMENT=Staging \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080
# The aspnet image ships a non-root "app" user (APP_UID).
USER $APP_UID
# The image has no curl/wget: the platform (or Compose) probes GET /health/live
# and GET /health/ready over HTTP instead of a Docker HEALTHCHECK.
ENTRYPOINT ["dotnet", "CircleShift.Api.dll"]
# Release step: docker run --rm ... circleshift-api:<sha> migrate

# ---- Web -------------------------------------------------------------------
FROM node:22-slim AS web-build
WORKDIR /src
RUN npm install --global pnpm@9.15.0
COPY package.json pnpm-workspace.yaml ./
COPY apps/web/ apps/web/
# No lockfile is committed yet, so the install resolves fresh (as in CI).
RUN pnpm install --no-frozen-lockfile && pnpm web:build

FROM nginxinc/nginx-unprivileged:1.27-alpine AS web
COPY --from=web-build /src/apps/web/dist/web/browser /usr/share/nginx/html
COPY infra/staging/nginx/default.conf.template /etc/nginx/templates/default.conf.template
# Where the API listens inside the private network.
ENV API_UPSTREAM=http://api:8080
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --retries=3 \
  CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/healthz"]
