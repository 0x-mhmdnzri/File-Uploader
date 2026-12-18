FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Compressor/Directory.Build.props Compressor/.editorconfig Compressor/
COPY Compressor/src/Compressor.Core/Compressor.Core.csproj Compressor/src/Compressor.Core/
COPY WebApi/WebApi.csproj WebApi/
RUN dotnet restore WebApi/WebApi.csproj
COPY Compressor/src/Compressor.Core/ Compressor/src/Compressor.Core/
COPY WebApi/ WebApi/
RUN dotnet publish WebApi/WebApi.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false \
    && mkdir -p /data/temp /data/uploads

# Single-instance, low-resource image: SQLite + local filesystem, non-root, no shell.
# Used by docker-compose.yml (target: slim). Chiseled images run in invariant globalization mode.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS slim
WORKDIR /app
COPY --from=build --chown=1654:1654 /data /data
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0 \
    Logging__FileSinks=false \
    Database__Provider=Sqlite \
    ConnectionStrings__Default="Data Source=/data/uploads.db" \
    StorageOptions__TempPath=/data/temp \
    StorageOptions__FinalPath=/data/uploads
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "WebApi.dll"]

# Default target, used by docker-compose.multi.yml and CI (its healthcheck needs bash).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
RUN mkdir -p /data/temp /data/uploads
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Database__Provider=Sqlite \
    ConnectionStrings__Default="Data Source=/data/uploads.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "WebApi.dll"]
