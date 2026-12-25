# One all-in-one runtime image (ARCH-080): API + web front end in one host.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.rsp Directory.Packages.props ./
COPY proto/ proto/
COPY src/Prospera.Contracts/Prospera.Contracts.csproj src/Prospera.Contracts/
COPY src/Prospera.Forecasting/Prospera.Forecasting.csproj src/Prospera.Forecasting/
COPY src/Prospera.Server/Prospera.Server.csproj src/Prospera.Server/
RUN dotnet restore src/Prospera.Server/Prospera.Server.csproj
COPY src/Prospera.Contracts/ src/Prospera.Contracts/
COPY src/Prospera.Forecasting/ src/Prospera.Forecasting/
COPY src/Prospera.Server/ src/Prospera.Server/
ARG PROSPERA_VERSION=0.0.0-local
RUN dotnet publish src/Prospera.Server/Prospera.Server.csproj -c Release -o /app --no-restore -p:InformationalVersion=$PROSPERA_VERSION

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
RUN mkdir -p /var/lib/prospera/keys && chown -R app:app /var/lib/prospera
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DataProtection__KeysPath=/var/lib/prospera/keys
EXPOSE 8080
ENTRYPOINT ["dotnet", "Prospera.Server.dll"]
