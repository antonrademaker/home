FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:ea6d09bb67f2edf18b69a5e94c74f510ef8bf32ffd51cc43898945c7ef622a9c AS build
WORKDIR /src

COPY global.json ./
COPY src/HomeEnergyDashboard.Core/ src/HomeEnergyDashboard.Core/
COPY src/HomeEnergyDashboard.Infrastructure/ src/HomeEnergyDashboard.Infrastructure/
COPY src/HomeEnergyDashboard.SharedUI/ src/HomeEnergyDashboard.SharedUI/
COPY src/HomeEnergyDashboard.Web/ src/HomeEnergyDashboard.Web/
RUN dotnet publish src/HomeEnergyDashboard.Web/HomeEnergyDashboard.Web.csproj --configuration Release --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:3723d866fb35d0169bb7725184bd20cffe7dc90f0a20c24669db0086b53fbabc AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./
COPY LICENSE /app/LICENSE
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HomeEnergyDashboard.Web.dll"]
