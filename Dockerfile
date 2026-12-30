FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/BondYieldBatch/BondYieldBatch.csproj src/BondYieldBatch/
RUN dotnet restore src/BondYieldBatch/BondYieldBatch.csproj

COPY src/BondYieldBatch/ src/BondYieldBatch/
RUN dotnet publish src/BondYieldBatch/BondYieldBatch.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "BondYieldBatch.dll"]
