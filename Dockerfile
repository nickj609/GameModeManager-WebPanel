# Multi-arch image (linux/amd64, linux/arm64). Framework-dependent on Microsoft's chiseled ASP.NET image: no shell, no
# package manager, runs as a non-root user, so few CVEs; a base-image patch is picked up by rebuilding.
ARG DOTNET_VERSION=10.0

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG TARGETARCH
ARG VERSION=0.1.0
WORKDIR /src
COPY src/GmmPanel/GmmPanel.csproj src/GmmPanel/
RUN dotnet restore src/GmmPanel/GmmPanel.csproj -a $TARGETARCH
COPY src/ src/
RUN dotnet publish src/GmmPanel/GmmPanel.csproj -c Release -a $TARGETARCH --no-restore --self-contained false \
        -p:Version=$VERSION -o /app \
    && mkdir -p /data

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled
WORKDIR /app
COPY --from=build /app .
# The panel's licence and those of what's in it, which ask to go along with every copy
COPY LICENSE docs/THIRD-PARTY.md ./
# The time zones (tzdata, from the SDK image): the chiseled image has none, so every zone would be UTC. Site settings, Time
# zone picks one for tasks and dates; TZ sets the host default. Arch-independent files, a few MB
COPY --from=build /usr/share/zoneinfo /usr/share/zoneinfo
# A named volume copies this empty, app-owned folder on first use, so the non-root user can write to it
COPY --from=build --chown=1654:1654 /data /data
ENV Urls=http://0.0.0.0:8080 \
    Panel__DataDirectory=/data \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
VOLUME /data
USER 1654
# No shell or curl here: the panel's own "health" command asks its /healthz. In the image, not the compose file, so it
# never runs against an older image that lacks the command
HEALTHCHECK --interval=1m --timeout=10s --start-period=30s --retries=3 CMD ["dotnet", "gmmpanel.dll", "health"]
ENTRYPOINT ["dotnet", "gmmpanel.dll"]
