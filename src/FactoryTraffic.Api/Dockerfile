FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/ src/
RUN dotnet restore src/FactoryTraffic.Api/FactoryTraffic.Api.csproj
RUN dotnet publish src/FactoryTraffic.Api/FactoryTraffic.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

FROM build AS migrator
RUN dotnet tool install --global dotnet-ef --version 10.0.15
ENV PATH="${PATH}:/root/.dotnet/tools"
ENTRYPOINT ["dotnet", "ef"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FactoryTraffic.Api.dll"]
