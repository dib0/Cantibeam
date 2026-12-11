# Cantibeam Portal. Build from the repository root:
#   docker build -f src/Cantibeam.Portal/Dockerfile -t cantibeam-portal .
# Run (data, database and keys in ./data):
#   docker run -p 8080:8080 -v ./data:/data cantibeam-portal
# Settings come from environment variables, such as Portal__PublicUrl, Database__Provider, Smtp__Host
# (see docs/portal/deployment.md).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/Cantibeam.Portal/Cantibeam.Portal.csproj -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
# The data directory holds the SQLite database, the encrypted files and the keys: map it to keep them.
RUN mkdir -p /data && chown "$APP_UID" /data
VOLUME /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Portal__DataDirectory=/data \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Cantibeam.Portal.dll"]
