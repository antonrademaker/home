FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
WORKDIR /src

COPY global.json ./
COPY src/HomeEnergyDashboard.Core/ src/HomeEnergyDashboard.Core/
COPY src/HomeEnergyDashboard.Infrastructure/ src/HomeEnergyDashboard.Infrastructure/
COPY src/HomeEnergyDashboard.SharedUI/ src/HomeEnergyDashboard.SharedUI/
COPY src/HomeEnergyDashboard.Web/ src/HomeEnergyDashboard.Web/
ARG IMAGE_VERSION=development
RUN case "$IMAGE_VERSION" in \
      development) ;; \
      *[!0-9.v]* | "") echo "Invalid image version." >&2; exit 1 ;; \
      *) printf '%s\n' "$IMAGE_VERSION" | grep -Eq '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' \
         || { echo "Invalid image version." >&2; exit 1; } ;; \
    esac \
    && dotnet publish src/HomeEnergyDashboard.Web/HomeEnergyDashboard.Web.csproj \
       --configuration Release --output /app/publish \
       "-p:InformationalVersion=$IMAGE_VERSION" -p:IncludeSourceRevisionInInformationalVersion=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./
COPY LICENSE /app/LICENSE
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HomeEnergyDashboard.Web.dll"]
