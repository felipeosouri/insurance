# Multi-stage build for InsuranceTech Demo Service
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy solution and project files for layer caching
COPY InsuranceTech.sln .
COPY InsuranceTech.Integration/InsuranceTech.Integration.csproj InsuranceTech.Integration/
COPY InsuranceTech.DemoService/InsuranceTech.DemoService.csproj InsuranceTech.DemoService/

RUN dotnet restore InsuranceTech.DemoService/InsuranceTech.DemoService.csproj

# Copy source and build
COPY . .
RUN dotnet publish InsuranceTech.DemoService/InsuranceTech.DemoService.csproj \
    -c Release -o /app/publish --no-restore

# Runtime image
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
EXPOSE 8080

COPY --from=build /app/publish .

ENTRYPOINT ["dotnet", "InsuranceTech.DemoService.dll"]
