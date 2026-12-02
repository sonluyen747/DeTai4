FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Shared/ Shared/
COPY KitchenWorker/ KitchenWorker/
RUN dotnet publish KitchenWorker/KitchenWorker.csproj -c Release -o /publish
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "KitchenWorker.dll"]
