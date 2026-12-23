FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props ./
COPY src/CafeStock.Web/CafeStock.Web.csproj src/CafeStock.Web/
RUN dotnet restore src/CafeStock.Web/CafeStock.Web.csproj

COPY src/CafeStock.Web/ src/CafeStock.Web/
RUN dotnet publish src/CafeStock.Web/CafeStock.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID

ENTRYPOINT ["dotnet", "CafeStock.Web.dll"]
