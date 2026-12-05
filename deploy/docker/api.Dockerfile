FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

COPY Ecom.Domain/Ecom.Domain.csproj Ecom.Domain/
COPY Ecom.Application/Ecom.Application.csproj Ecom.Application/
COPY Ecom.Infrastructure/Ecom.Infrastructure.csproj Ecom.Infrastructure/
COPY Ecom.API/Ecom.API.csproj Ecom.API/
RUN dotnet restore Ecom.API/Ecom.API.csproj

COPY Ecom.Domain/ Ecom.Domain/
COPY Ecom.Application/ Ecom.Application/
COPY Ecom.Infrastructure/ Ecom.Infrastructure/
COPY Ecom.API/ Ecom.API/
COPY deploy/ubuntu/ deploy/ubuntu/
RUN dotnet publish Ecom.API/Ecom.API.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0 \
    PLAYWRIGHT_BROWSERS_PATH=/ms-playwright

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && install -d /usr/share/postgresql-common/pgdg \
    && curl --fail --silent --show-error \
        -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc \
        https://www.postgresql.org/media/keys/ACCC4CF8.asc \
    && echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt noble-pgdg main" \
        > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client-18 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish/ ./
RUN chmod 0755 .playwright/node/linux-x64/node \
    && .playwright/node/linux-x64/node .playwright/package/cli.js install --with-deps chromium \
    && mkdir -p /var/lib/aljawhara/monitoring /var/backups/aljawhara /home/app/.config /home/app/.cache \
    && chown -R app:app /var/lib/aljawhara /var/backups/aljawhara /home/app /ms-playwright

USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Ecom.API.dll"]
