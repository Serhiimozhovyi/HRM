# Демо-образ HRM AgriChain: обидва SPA + хости Web, Public, Worker, Migrator в одному образі (команда обирає хост).
# Лише для показу на власному комп'ютері; не для PredProd/Prod.
FROM node:22-bookworm AS frontend
WORKDIR /src
COPY src/frontend/package.json src/frontend/package-lock.json ./
RUN npm ci
COPY src/frontend/ ./
RUN npm run build && npm run build:portal

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
WORKDIR /src
COPY src/backend/ ./
RUN for h in Web Public Worker Migrator; do \
      dotnet publish Hosts/Hrm.$h/Hrm.$h.csproj -c Release -o /out/$h || exit 1; \
    done

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends postgresql-client && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=backend /out/ ./
COPY --from=frontend /src/dist/talent-os/browser ./www/talent-os
COPY --from=frontend /src/dist/candidate-portal/browser ./www/candidate-portal
ENV ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local
