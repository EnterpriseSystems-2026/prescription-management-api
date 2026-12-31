# Multi-stage production Dockerfile for Drugs 4U Prescription Management API (.NET 10)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/PrescriptionManagement.Domain/PrescriptionManagement.Domain.csproj src/PrescriptionManagement.Domain/packages.lock.json src/PrescriptionManagement.Domain/
COPY src/PrescriptionManagement.Application/PrescriptionManagement.Application.csproj src/PrescriptionManagement.Application/packages.lock.json src/PrescriptionManagement.Application/
COPY src/PrescriptionManagement.Infrastructure/PrescriptionManagement.Infrastructure.csproj src/PrescriptionManagement.Infrastructure/packages.lock.json src/PrescriptionManagement.Infrastructure/
COPY src/PrescriptionManagement.Api/PrescriptionManagement.Api.csproj src/PrescriptionManagement.Api/packages.lock.json src/PrescriptionManagement.Api/

RUN dotnet restore src/PrescriptionManagement.Api/PrescriptionManagement.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/PrescriptionManagement.Api/PrescriptionManagement.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    -warnaserror

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

USER $APP_UID
ENTRYPOINT ["dotnet", "PrescriptionManagement.Api.dll"]
