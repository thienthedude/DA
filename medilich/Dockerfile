FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/CareFlow.Domain/CareFlow.Domain.csproj src/CareFlow.Domain/
COPY src/CareFlow.Application/CareFlow.Application.csproj src/CareFlow.Application/
COPY src/CareFlow.Infrastructure/CareFlow.Infrastructure.csproj src/CareFlow.Infrastructure/
COPY src/CareFlow.Web/CareFlow.Web.csproj src/CareFlow.Web/

RUN dotnet restore src/CareFlow.Web/CareFlow.Web.csproj

COPY src/ src/
RUN dotnet publish src/CareFlow.Web/CareFlow.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    TZ=Asia/Ho_Chi_Minh

COPY --from=build /app/publish ./
RUN mkdir -p /app/App_Data

EXPOSE 8080
ENTRYPOINT ["dotnet", "CareFlow.Web.dll"]
