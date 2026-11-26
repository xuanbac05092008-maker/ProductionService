FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /

COPY ./ProductionService.Api/ProductionService.Api.csproj ProductionService.Api/
COPY ./ProductionService.Application/ProductionService.Application.csproj ProductionService.Application/
COPY ./ProductionService.Domain/ProductionService.Domain.csproj ProductionService.Domain/
COPY ./ProductionService.Infrastructure/ProductionService.Infrastructure.csproj ProductionService.Infrastructure/

RUN dotnet restore ProductionService.Api/ProductionService.Api.csproj

COPY ./ProductionService.Api/ ProductionService.Api/
COPY ./ProductionService.Application/ ProductionService.Application/
COPY ./ProductionService.Domain/ ProductionService.Domain/
COPY ./ProductionService.Infrastructure/ ProductionService.Infrastructure/

RUN dotnet publish ProductionService.Api/ProductionService.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./

ENV ASPNETCORE_URLS=http://+:5010
EXPOSE 5010

ENTRYPOINT ["dotnet", "ProductionService.Api.dll"]
