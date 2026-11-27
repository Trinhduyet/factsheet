FROM node:22-alpine AS client-build
WORKDIR /client
RUN corepack enable
COPY ClientApp/package.json ClientApp/yarn.lock ClientApp/.yarnrc.yml ./
RUN yarn install --immutable
COPY ClientApp/ ./
RUN yarn build

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS server-build
WORKDIR /source
COPY src/Factsheet.Web/Factsheet.Web.csproj src/Factsheet.Web/
RUN dotnet restore src/Factsheet.Web/Factsheet.Web.csproj
COPY src/Factsheet.Web/ src/Factsheet.Web/
COPY --from=client-build /client/dist/ /source/ClientApp/dist/
RUN dotnet publish src/Factsheet.Web/Factsheet.Web.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
WORKDIR /app
COPY --from=server-build /publish/ ./
RUN mkdir -p /data && chown -R $APP_UID:$APP_UID /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    FACTSHEET_DATA_PATH=/data \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Factsheet.Web.dll"]
