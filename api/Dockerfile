FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine@sha256:044eb0d119adb0b9f8a2a9ad039742d61aa70ff17a8e9d67648464250da0193e AS build
WORKDIR /repo/api
COPY api/Directory.Build.props api/global.json ./
COPY api/Kuebiko.Api/Kuebiko.Api.csproj api/Kuebiko.Api/packages.lock.json Kuebiko.Api/
RUN dotnet restore Kuebiko.Api --locked-mode
COPY contract/schemas ../contract/schemas
COPY api/Kuebiko.Api Kuebiko.Api

FROM build AS publish
RUN dotnet publish Kuebiko.Api -c Release -o /app --no-restore

FROM build AS test
COPY api/Kuebiko.Api.Tests/Kuebiko.Api.Tests.csproj api/Kuebiko.Api.Tests/packages.lock.json Kuebiko.Api.Tests/
RUN dotnet restore Kuebiko.Api.Tests --locked-mode
COPY api/Kuebiko.Api.Tests Kuebiko.Api.Tests
RUN dotnet build Kuebiko.Api.Tests --no-restore
CMD ["dotnet", "test", "Kuebiko.Api.Tests", "--no-build"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine@sha256:9dd98219c969bce690111b002347724bbcb903c4604ec3bd09b452ed640b816a
WORKDIR /app
COPY --from=publish /app .
USER $APP_UID
CMD ["dotnet", "Kuebiko.Api.dll"]
