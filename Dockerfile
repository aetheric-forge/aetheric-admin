# Keep the project tree intact for relative imports and ProjectReference paths.
# Only restore inputs cross into the SDK stage before restore (legacy Docker compatible).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS inputs
WORKDIR /src
COPY . .
RUN mkdir /restore && find . -type f \( \
    -iname '*.*proj' -o -iname '*.props' -o -iname '*.targets' \
    -o -iname 'packages*.lock.json' -o -iname 'nuget.config' -o -iname 'global.json' \
    -o -iname '*.rsp' -o -iname '*.sln' -o -iname '*.slnx' \
    \) -exec cp --parents -t /restore {} +

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY --from=inputs /restore/ ./
RUN dotnet restore src/AethericAdmin.Web/AethericAdmin.Web.csproj -p:Configuration=Release -m:1

COPY . .
RUN dotnet publish src/AethericAdmin.Web/AethericAdmin.Web.csproj --no-restore -m:1 \
    -c Release \
    -o /app/publish
RUN test -s /app/publish/wwwroot/_framework/blazor.web.js

# Runtime Stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# Private CA trust comes from the deployment at runtime.
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080

EXPOSE 8080

ENTRYPOINT ["dotnet", "AethericAdmin.Web.dll"]
