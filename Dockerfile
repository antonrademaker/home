FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:c1d04c8abb2a222dbf822f04d7bdf9d7a5149d28ca58f3be4309d101b3b3ce65 AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:926c3f61cc06a7e7f3e1138cb55e318db69c0c7e702b9abefe610bf869fe8223 AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./
COPY LICENSE /app/LICENSE
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "HomeEnergyDashboard.Web.dll"]
