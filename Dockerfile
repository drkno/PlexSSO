FROM node:26-alpine AS react-builder
COPY ./ui /ui
WORKDIR /ui
RUN rm -f /usr/local/bin/yarn* && \
    npm install -g corepack@latest && \
    corepack yarn
COPY ./backend/Plugins /backend/Plugins
RUN corepack yarn build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS aspnet-builder
COPY ./backend /backend
WORKDIR /backend
RUN dotnet restore && \
    dotnet publish PlexSSO.sln -c Release -o build /p:CopyOutputSymbolsToPublishDirectory=false /p:DebugType=None /p:DebugSymbols=false && \
    rm build/ui/index.html
COPY --from=react-builder /ui/build /backend/build/ui

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=aspnet-builder /backend/build /app
COPY docker-entrypoint.sh /app/
RUN mkdir -p /config && \
    chown $APP_UID:$APP_UID /config && \
    chmod 700 /config
ENTRYPOINT ["sh", "/app/docker-entrypoint.sh"]
EXPOSE 4200
VOLUME [ "/config" ]
HEALTHCHECK --interval=30s --timeout=30s --start-period=5s --retries=3 CMD [ "dotnet", "PlexSSO.dll", "--healthcheck" ]
