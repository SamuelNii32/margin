# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src

COPY global.json Directory.Packages.props Margin.slnx ./
COPY backend/Margin.Api/Margin.Api.csproj backend/Margin.Api/
COPY backend/Margin.Api.Tests/Margin.Api.Tests.csproj backend/Margin.Api.Tests/
RUN dotnet restore Margin.slnx

FROM restore AS source
COPY backend/ backend/

FROM source AS test
RUN dotnet build Margin.slnx -c Release --no-restore
ENTRYPOINT ["dotnet", "test", "Margin.slnx", "-c", "Release", "--no-build", "--no-restore", "--verbosity", "minimal"]

FROM source AS publish
RUN dotnet publish backend/Margin.Api/Margin.Api.csproj \
    -c Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0

COPY --from=publish --chown=app:app /app/publish/ ./
RUN mkdir -p /app/data-protection-keys && chown app:app /app/data-protection-keys

USER app
EXPOSE 10000

CMD ["sh", "-c", "exec dotnet Margin.Api.dll --urls http://0.0.0.0:${PORT:-10000}"]
