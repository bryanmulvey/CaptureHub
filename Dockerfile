# syntax=docker/dockerfile:1.7
# Multi-stage build: Node builds the SPA, the .NET SDK publishes the host, a chiseled runtime image runs it.
# Base images are pinned by tag AND digest (spec 09). Update deliberately; see docs/decisions/versions.md.
ARG NODE_IMAGE=node:22.23.5-bookworm-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:90e7fd8e883c907d946b623372587fbca8c4f89e10823881f38409610c907fde
# "-extra" = ICU + tzdata. ICU is REQUIRED: without it string.Normalize (NFKC tag names) silently does nothing.
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled-extra@sha256:ec3eec864c197dc642d95cb0c5439cf4c8b8b2d12a1de3d93438580f3dace63e

# Optional: trust an extra CA while building (e.g. behind a TLS-intercepting proxy). Empty unless you supply one:
#   docker build --build-context extra-ca=/dir/containing/ca-bundle.crt ...   (see scripts/build-image.sh)
# Only used by the build stages; it is never copied into the runtime image.
FROM scratch AS extra-ca

FROM ${NODE_IMAGE} AS web
WORKDIR /src/web
COPY --from=extra-ca / /etc/extra-ca/
COPY src/web/package.json src/web/package-lock.json ./
RUN if [ -f /etc/extra-ca/ca-bundle.crt ]; then export NODE_EXTRA_CA_CERTS=/etc/extra-ca/ca-bundle.crt; fi; \
    npm ci --no-audit --no-fund
COPY src/web/ ./
# vite writes to ../CaptureHub.Host/wwwroot, i.e. /src/CaptureHub.Host/wwwroot
RUN npm run build

FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY --from=extra-ca / /etc/extra-ca/
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/CaptureHub.Domain/CaptureHub.Domain.csproj src/CaptureHub.Domain/packages.lock.json src/CaptureHub.Domain/
COPY src/CaptureHub.Application/CaptureHub.Application.csproj src/CaptureHub.Application/packages.lock.json src/CaptureHub.Application/
COPY src/CaptureHub.Infrastructure/CaptureHub.Infrastructure.csproj src/CaptureHub.Infrastructure/packages.lock.json src/CaptureHub.Infrastructure/
COPY src/CaptureHub.Host/CaptureHub.Host.csproj src/CaptureHub.Host/packages.lock.json src/CaptureHub.Host/
RUN if [ -f /etc/extra-ca/ca-bundle.crt ]; then export SSL_CERT_FILE=/etc/extra-ca/ca-bundle.crt; fi; \
    dotnet restore src/CaptureHub.Host/CaptureHub.Host.csproj --locked-mode
COPY src/CaptureHub.Domain/ src/CaptureHub.Domain/
COPY src/CaptureHub.Application/ src/CaptureHub.Application/
COPY src/CaptureHub.Infrastructure/ src/CaptureHub.Infrastructure/
COPY src/CaptureHub.Host/ src/CaptureHub.Host/
COPY --from=web /src/CaptureHub.Host/wwwroot/ src/CaptureHub.Host/wwwroot/
RUN dotnet publish src/CaptureHub.Host/CaptureHub.Host.csproj -c Release --no-restore -o /app /p:UseAppHost=false
# The chiseled image has no shell: prepare the writable data layout here and copy it with numeric ownership.
RUN mkdir -p /data/blobs /data/staging /data/transfers /data/keys

FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
COPY --from=build /app/ ./
COPY --from=build --chown=1654:1654 /data /data
ENV ASPNETCORE_URLS=http://+:8080 \
    DATA_ROOT=/data \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_gcServer=0 \
    DOTNET_TieredPGO=0
EXPOSE 8080
# Non-root (the base image's built-in "app" user, uid 1654).
USER 1654
ENTRYPOINT ["dotnet", "CaptureHub.Host.dll"]
