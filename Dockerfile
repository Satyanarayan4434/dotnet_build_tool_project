FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props BeanLedger.csproj ./
COPY src/CafeStock.Data/CafeStock.Data.csproj src/CafeStock.Data/
RUN dotnet restore BeanLedger.csproj

COPY . .
RUN dotnet publish BeanLedger.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID

ENTRYPOINT ["dotnet", "BeanLedger.dll"]
