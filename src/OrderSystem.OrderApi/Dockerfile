FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/OrderSystem.Contracts/OrderSystem.Contracts.csproj src/OrderSystem.Contracts/
COPY src/OrderSystem.Infrastructure/OrderSystem.Infrastructure.csproj src/OrderSystem.Infrastructure/
COPY src/OrderSystem.OrderApi/OrderSystem.OrderApi.csproj src/OrderSystem.OrderApi/

RUN dotnet restore src/OrderSystem.OrderApi/OrderSystem.OrderApi.csproj

COPY src/OrderSystem.Contracts/ src/OrderSystem.Contracts/
COPY src/OrderSystem.Infrastructure/ src/OrderSystem.Infrastructure/
COPY src/OrderSystem.OrderApi/ src/OrderSystem.OrderApi/

RUN dotnet publish src/OrderSystem.OrderApi/OrderSystem.OrderApi.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "OrderSystem.OrderApi.dll"]
