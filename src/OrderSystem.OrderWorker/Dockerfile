FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/OrderSystem.Contracts/OrderSystem.Contracts.csproj src/OrderSystem.Contracts/
COPY src/OrderSystem.Infrastructure/OrderSystem.Infrastructure.csproj src/OrderSystem.Infrastructure/
COPY src/OrderSystem.OrderWorker/OrderSystem.OrderWorker.csproj src/OrderSystem.OrderWorker/

RUN dotnet restore src/OrderSystem.OrderWorker/OrderSystem.OrderWorker.csproj

COPY src/OrderSystem.Contracts/ src/OrderSystem.Contracts/
COPY src/OrderSystem.Infrastructure/ src/OrderSystem.Infrastructure/
COPY src/OrderSystem.OrderWorker/ src/OrderSystem.OrderWorker/

RUN dotnet publish src/OrderSystem.OrderWorker/OrderSystem.OrderWorker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "OrderSystem.OrderWorker.dll"]
