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
COPY Directory.Build.props Directory.Build.targets ./
COPY BuildingBlocks/SoulPilates.SharedKernel/SoulPilates.SharedKernel.csproj BuildingBlocks/SoulPilates.SharedKernel/
COPY Modules/SoulPilates.Modules.Administration/SoulPilates.Modules.Administration.csproj Modules/SoulPilates.Modules.Administration/
COPY Modules/SoulPilates.Modules.Catalog/SoulPilates.Modules.Catalog.csproj Modules/SoulPilates.Modules.Catalog/
COPY Modules/SoulPilates.Modules.Media/SoulPilates.Modules.Media.csproj Modules/SoulPilates.Modules.Media/
COPY Modules/SoulPilates.Modules.StudioRentals/SoulPilates.Modules.StudioRentals.csproj Modules/SoulPilates.Modules.StudioRentals/
COPY Modules/SoulPilates.Modules.Clients/SoulPilates.Modules.Clients.csproj Modules/SoulPilates.Modules.Clients/
COPY Modules/SoulPilates.Modules.Staff/SoulPilates.Modules.Staff.csproj Modules/SoulPilates.Modules.Staff/
COPY Modules/SoulPilates.Modules.Identity/SoulPilates.Modules.Identity.csproj Modules/SoulPilates.Modules.Identity/
COPY Modules/SoulPilates.Modules.Scheduling/SoulPilates.Modules.Scheduling.csproj Modules/SoulPilates.Modules.Scheduling/
COPY Modules/SoulPilates.Modules.Memberships/SoulPilates.Modules.Memberships.csproj Modules/SoulPilates.Modules.Memberships/
COPY Modules/SoulPilates.Modules.Billing/SoulPilates.Modules.Billing.csproj Modules/SoulPilates.Modules.Billing/
COPY Modules/SoulPilates.Modules.Accounting/SoulPilates.Modules.Accounting.csproj Modules/SoulPilates.Modules.Accounting/
COPY Modules/SoulPilates.Modules.Payroll/SoulPilates.Modules.Payroll.csproj Modules/SoulPilates.Modules.Payroll/
COPY Modules/SoulPilates.Modules.Marketing/SoulPilates.Modules.Marketing.csproj Modules/SoulPilates.Modules.Marketing/
COPY Modules/SoulPilates.Modules.Reporting/SoulPilates.Modules.Reporting.csproj Modules/SoulPilates.Modules.Reporting/
COPY Modules/SoulPilates.Modules.Notifications/SoulPilates.Modules.Notifications.csproj Modules/SoulPilates.Modules.Notifications/
COPY Modules/SoulPilates.Modules.Payments/SoulPilates.Modules.Payments.csproj Modules/SoulPilates.Modules.Payments/
COPY Modules/SoulPilates.Modules.Equipment/SoulPilates.Modules.Equipment.csproj Modules/SoulPilates.Modules.Equipment/
COPY SoulPilates.Core/*.csproj                 SoulPilates.Core/
COPY SoulPilates.Infrastructure/*.csproj       SoulPilates.Infrastructure/
COPY SoulPilates.Services/*.csproj             SoulPilates.Services/
COPY SoulPilates.API/*.csproj                  SoulPilates.API/
RUN dotnet restore SoulPilates.API/SoulPilates.API.csproj

# Copy the rest and publish
COPY BuildingBlocks/ BuildingBlocks/
COPY Modules/ Modules/
COPY SoulPilates.Core/                 SoulPilates.Core/
COPY SoulPilates.Infrastructure/       SoulPilates.Infrastructure/
COPY SoulPilates.Services/             SoulPilates.Services/
COPY SoulPilates.API/                  SoulPilates.API/
RUN dotnet publish SoulPilates.API/SoulPilates.API.csproj \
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
