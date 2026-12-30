# ───────────────────────────────────────────────────────────────────────
#  Soul Pilates — Backend (.NET 10) Dockerfile
#  Build context: repo root
#  Build:   docker build -t soulpilates/backend:latest -f SoulPilates.API/Dockerfile .
# ───────────────────────────────────────────────────────────────────────

# Stage 1 — restore + publish
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj graph for layer caching
COPY SoulPilates.slnx ./
COPY Directory.Build.props ./
COPY SoulPilates.Core/*.csproj                 SoulPilates.Core/
COPY SoulPilates.Infrastructure/*.csproj       SoulPilates.Infrastructure/
COPY SoulPilates.Services/*.csproj             SoulPilates.Services/
COPY SoulPilates.API/*.csproj                  SoulPilates.API/
RUN dotnet restore SoulPilates.API/SoulPilates.API.csproj

# Copy the rest and publish
COPY SoulPilates.Core/                 SoulPilates.Core/
COPY SoulPilates.Infrastructure/       SoulPilates.Infrastructure/
COPY SoulPilates.Services/             SoulPilates.Services/
COPY SoulPilates.API/                  SoulPilates.API/
ARG PAYMENT_BUILD=STANDARD
RUN dotnet publish -p:PaymentBuild=$PAYMENT_BUILD SoulPilates.API/SoulPilates.API.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

# Stage 2 — runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# ImageSharp needs libfontconfig1 etc., aspnet base already has the GDI deps.
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV DOTNET_RUNNING_IN_CONTAINER=true

EXPOSE 8080
ENTRYPOINT ["dotnet", "SoulPilates.API.dll"]
