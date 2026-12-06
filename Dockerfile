FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:529e320c926237e4e65460db697c580d8f83c0c573bb340e6846a7e8d46cb8bf AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./
COPY LICENSE /app/LICENSE
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HomeEnergyDashboard.Web.dll"]
