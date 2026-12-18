# xFlow AI CRM API - multi-stage build. Build context = repository root:
#   docker build -f backend/Dockerfile -t xflow-crm-api .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
# restore first (cached layer as long as project files do not change)
COPY backend/src/XFlow.Crm.Core/XFlow.Crm.Core.csproj backend/src/XFlow.Crm.Core/
COPY backend/src/XFlow.Crm.Infrastructure/XFlow.Crm.Infrastructure.csproj backend/src/XFlow.Crm.Infrastructure/
COPY backend/src/XFlow.Crm.Api/XFlow.Crm.Api.csproj backend/src/XFlow.Crm.Api/
RUN dotnet restore backend/src/XFlow.Crm.Api/XFlow.Crm.Api.csproj
COPY backend/src backend/src
RUN dotnet publish backend/src/XFlow.Crm.Api/XFlow.Crm.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    Storage__RootPath=/app/storage
COPY --from=build /app/publish .
RUN mkdir -p /app/storage && chown -R $APP_UID:$APP_UID /app/storage
# non-root user shipped with the .NET 8 images (uid 1654)
USER $APP_UID
EXPOSE 8080
VOLUME ["/app/storage"]
# the runtime image has no curl/wget: probe /health with bash's /dev/tcp
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 \
  CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && head -n1 <&3 | grep -q " 200"' || exit 1
ENTRYPOINT ["dotnet", "XFlow.Crm.Api.dll"]
