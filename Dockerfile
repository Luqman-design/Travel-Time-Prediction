# The image the aSTEP server runs (built by .github/workflows/deploy.yml on every push to main).
# One container: the .NET API, which also serves the built Svelte frontend. Listens on port 3000.
# The ML service is not part of this image yet, so /travel-time uses the static estimate.

# 1. Build the frontend into static files.
FROM node:22-alpine AS frontend
WORKDIR /src
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
# "." makes the API calls relative to the page, so they work under the server path.
ENV VITE_API_URL=.
RUN npm run build

# 2. Build the backend.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
WORKDIR /src
COPY backend/TravelTime.Api/TravelTime.Api.csproj TravelTime.Api/
COPY backend/TravelTime.PathFinding/TravelTime.PathFinding.csproj TravelTime.PathFinding/
RUN dotnet restore TravelTime.Api/TravelTime.Api.csproj
COPY backend/TravelTime.Api/ TravelTime.Api/
COPY backend/TravelTime.PathFinding/ TravelTime.PathFinding/
RUN dotnet publish TravelTime.Api/TravelTime.Api.csproj --configuration Release --output /app --no-restore

# 3. The image that runs: the backend, with the frontend in wwwroot.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=backend /app ./
COPY --from=frontend /src/dist ./wwwroot
ENV PORT=3000
EXPOSE 3000
ENTRYPOINT ["dotnet", "TravelTime.Api.dll"]
