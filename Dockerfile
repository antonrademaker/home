FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./
COPY LICENSE /app/LICENSE
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HomeEnergyDashboard.Web.dll"]
