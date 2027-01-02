# One image for every arrangement (ARCH-080): which parts a container runs is settings, not a build.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.rsp Directory.Packages.props ./
COPY src/Foyer.Contracts/Foyer.Contracts.csproj src/Foyer.Contracts/
COPY src/Foyer.Shared/Foyer.Shared.csproj src/Foyer.Shared/
COPY src/Foyer.Host/Foyer.Host.csproj src/Foyer.Host/
COPY src/Modules/Mise/Mise.Server.csproj src/Modules/Mise/
COPY src/Modules/Mise.Contracts/Mise.Contracts.csproj src/Modules/Mise.Contracts/
COPY src/Modules/Potager/Potager.csproj src/Modules/Potager/
COPY src/Modules/Potager.Contracts/Potager.Contracts.csproj src/Modules/Potager.Contracts/
COPY src/Modules/Feeding.Contracts/Feeding.Contracts.csproj src/Modules/Feeding.Contracts/
COPY src/Modules/Feeding.Core/Feeding.Core.csproj src/Modules/Feeding.Core/
COPY src/Modules/Feeding.Module/Feeding.Module.csproj src/Modules/Feeding.Module/
COPY src/Modules/Prospera/Prospera.Server.csproj src/Modules/Prospera/
COPY src/Modules/Prospera.Contracts/Prospera.Contracts.csproj src/Modules/Prospera.Contracts/
COPY src/Modules/Prospera.Forecasting/Prospera.Forecasting.csproj src/Modules/Prospera.Forecasting/
COPY src/Modules/Tablinum/Tablinum.csproj src/Modules/Tablinum/
COPY src/Modules/Tablinum.Contracts/Tablinum.Contracts.csproj src/Modules/Tablinum.Contracts/
RUN dotnet restore src/Foyer.Host/Foyer.Host.csproj
COPY proto/ proto/
COPY src/ src/
# STANDINS=true builds in the two small parts the smoke test uses. Never set it for a real image.
ARG STANDINS=false
COPY tests/Foyer.StandIns/ tests/Foyer.StandIns/
# What scripts/version.sh says: the build's number, commit and time.
ARG FOYER_VERSION=local
RUN dotnet publish src/Foyer.Host/Foyer.Host.csproj -c Release -o /app -p:StandIns=$STANDINS -p:InformationalVersion=$FOYER_VERSION

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
RUN mkdir -p /var/lib/foyer/keys /var/lib/foyer/files && chown -R app:app /var/lib/foyer
COPY --from=build /app .
# "docker compose exec foyer foyer first-code": what whoever runs the server types there. Without the word, one misspelt would start a second Foyer.
RUN printf '#!/bin/sh\nexec dotnet /app/Foyer.Host.dll command "$@"\n' > /usr/local/bin/foyer && chmod 755 /usr/local/bin/foyer
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DataProtection__KeysPath=/var/lib/foyer/keys
EXPOSE 8080
ENTRYPOINT ["dotnet", "Foyer.Host.dll"]
